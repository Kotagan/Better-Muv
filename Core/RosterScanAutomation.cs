using BetterMuv.Models;
using BetterMuv.Services;
using BetterMuv.Services.Roster;

namespace BetterMuv.Core;

/// <summary>
/// 扫描录入：主页 → 生徒 → キャラクター強化（头像匹配写入角色）；
/// 主页 → アイテム → メモリー（卡片图匹配写入回忆）。
/// 不点左上角头像；只增改 owned，不删除已有条目。
/// </summary>
public sealed class RosterScanAutomation
{
    private const double NavThreshold = 0.55;
    private const double EnhanceThreshold = 0.48;
    private const double AvatarThreshold = 0.55;
    private const double MemoryThreshold = 0.52;
    private const int MaxScrolls = 14;
    private const int EmptyPagesToStop = 2;
    /// <summary>头像素材偏小，单尺度足够且远快于多尺度全表扫描。</summary>
    private static readonly double[] AvatarScales = [2.2, 2.8];
    private static readonly double[] MemoryScales = [1.8, 2.4];
    private static readonly string[] MemoryTabPhrases = ["メモリー", "メモリ", "回忆", "MEMORY"];
    private static readonly string[] EnhancePhrases = ["キャラクター強化", "キャラクター", "強化"];

    private readonly AutomationConfig _config;
    private readonly ScreenAutomation _screen;
    private readonly Action<string> _log;
    private readonly TemplateMatcher _studentNav;
    private readonly TemplateMatcher _itemNav;
    private readonly TemplateMatcher _enhance;

    public RosterScanAutomation(AutomationConfig config, Action<string> log)
    {
        _config = config;
        _log = log;
        _screen = new ScreenAutomation(config, log);
        _studentNav = TemplateAssets.Load("nav-student.png");
        _itemNav = TemplateAssets.Load("nav-item.png");
        _enhance = TemplateAssets.Load("student-character-enhance.png");
    }

    public async Task<TaskRunResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GameWindow window = _screen.FindWindow(_config.WindowTitleKeyword);
        _log($"扫描录入：已找到窗口 {window.Title}");
        if (!await _screen.FocusAsync(window.Handle, cancellationToken))
            return TaskRunResult.Fail("未能将游戏置于前台");

        await Task.Delay(200, cancellationToken);
        window = await _screen.EnsurePreferredClientAsync(window, cancellationToken);
        _log($"扫描录入：客户区 {window.ClientRect.Width}×{window.ClientRect.Height}");

        string? avatarDir = FormationEditor.ResolveAvatarDirectory();
        string? memoryDir = ResolveMemoryCardDirectory();
        if (avatarDir is null && memoryDir is null)
            return TaskRunResult.Fail("找不到头像/回忆卡图目录（vendor/Izanami-Lab/data/images）");

        var home = new HomePresence(_config, _screen, _log);
        (window, bool onHome) = await home.EnsureAsync(window, "扫描录入", cancellationToken);
        if (!onHome)
            return TaskRunResult.Fail("未能回到主界面");

        RosterData roster = RosterStore.Load();
        RosterCatalog catalog = RosterCatalogLoader.Load();
        int addedChars = 0, knownChars = 0, addedMems = 0, knownMems = 0;

        if (avatarDir is not null)
        {
            _log("扫描录入：开始扫描角色（生徒 → キャラクター強化）。");
            (window, addedChars, knownChars) = await ScanCharactersAsync(
                window, roster, catalog, avatarDir, cancellationToken);
            await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken);
            window = _screen.Refresh(window);
            (window, onHome) = await home.EnsureAsync(window, "扫描录入-角色后", cancellationToken);
            if (!onHome)
                _log("扫描录入：角色扫完后未确认主页，继续尝试回忆。");
        }
        else
            _log("扫描录入：无角色头像目录，跳过角色扫描。");

        if (memoryDir is not null)
        {
            _log("扫描录入：开始扫描回忆（アイテム → メモリー）。");
            (window, addedMems, knownMems) = await ScanMemoriesAsync(
                window, roster, catalog, memoryDir, cancellationToken);
        }
        else
            _log("扫描录入：无回忆卡图目录，跳过回忆扫描。");

        RosterStore.Save(roster);
        try { RosterStore.ExportIzanamiCharConfig(roster, catalog); }
        catch (Exception ex) { _log("扫描录入：导出 Izanami 配置失败 — " + ex.Message); }

        await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken);
        string summary =
            $"角色 +{addedChars}（共识 {knownChars}），回忆 +{addedMems}（共识 {knownMems}）";
        _log("扫描录入：完成 — " + summary);
        if (knownChars + knownMems == 0)
            return TaskRunResult.Fail("未识别到任何角色/回忆（请确认已进强化/回忆页且素材目录可用）");
        return TaskRunResult.Success(summary);
    }

    private async Task<(GameWindow Window, int Added, int Found)> ScanCharactersAsync(
        GameWindow window,
        RosterData roster,
        RosterCatalog catalog,
        string avatarDir,
        CancellationToken cancellationToken)
    {
        if (!await OpenStudentEnhanceAsync(window, cancellationToken))
        {
            _log("扫描录入：未能进入キャラクター強化。");
            return (window, 0, 0);
        }

        window = _screen.Refresh(window);
        var matchers = LoadIdMatchers(avatarDir, catalog.Characters.Select(c => c.Id));
        if (matchers.Count == 0)
        {
            _log("扫描录入：图鉴角色均无对应头像文件。");
            return (window, 0, 0);
        }

        var found = new Dictionary<int, double>();
        int empty = 0;
        for (int scroll = 0; scroll <= MaxScrolls; scroll++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            window = _screen.Refresh(window);
            int before = found.Count;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ScanPage(
                window,
                _config.RosterCharListTopLeft,
                _config.RosterCharListSize,
                matchers,
                found,
                AvatarThreshold,
                AvatarScales,
                "角色");
            int gained = found.Count - before;
            _log($"扫描录入：角色页滚 {scroll}，本页新增 {gained}，累计 {found.Count}/{matchers.Count}（{sw.ElapsedMilliseconds}ms）。");
            if (gained == 0) empty++;
            else empty = 0;
            if (empty >= EmptyPagesToStop || found.Count >= matchers.Count)
                break;
            if (scroll == MaxScrolls) break;
            await _screen.WheelAsync(
                window, _config.RosterCharListScrollClick, wheelNotches: -4,
                reason: "角色列表下滚", cancellationToken);
            await Task.Delay(400, cancellationToken);
        }

        int added = ApplyCharacters(roster, catalog, found.Keys);
        return (_screen.Refresh(window), added, found.Count);
    }

    private async Task<(GameWindow Window, int Added, int Found)> ScanMemoriesAsync(
        GameWindow window,
        RosterData roster,
        RosterCatalog catalog,
        string memoryDir,
        CancellationToken cancellationToken)
    {
        if (!await OpenMemoryAlbumAsync(window, cancellationToken))
        {
            _log("扫描录入：未能进入メモリー页。");
            return (window, 0, 0);
        }

        window = _screen.Refresh(window);
        var matchers = LoadIdMatchers(memoryDir, catalog.Memories.Select(m => m.Id));
        if (matchers.Count == 0)
        {
            _log("扫描录入：图鉴回忆均无对应卡图文件。");
            return (window, 0, 0);
        }

        var found = new Dictionary<int, double>();
        int empty = 0;
        for (int scroll = 0; scroll <= MaxScrolls; scroll++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            window = _screen.Refresh(window);
            int before = found.Count;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ScanPage(
                window,
                _config.RosterMemoryListTopLeft,
                _config.RosterMemoryListSize,
                matchers,
                found,
                MemoryThreshold,
                MemoryScales,
                "回忆");
            int gained = found.Count - before;
            _log($"扫描录入：回忆页滚 {scroll}，本页新增 {gained}，累计 {found.Count}/{matchers.Count}（{sw.ElapsedMilliseconds}ms）。");
            if (gained == 0) empty++;
            else empty = 0;
            if (empty >= EmptyPagesToStop || found.Count >= matchers.Count)
                break;
            if (scroll == MaxScrolls) break;
            await _screen.WheelAsync(
                window, _config.RosterMemoryListScrollClick, wheelNotches: -4,
                reason: "回忆列表下滚", cancellationToken);
            await Task.Delay(400, cancellationToken);
        }

        int added = ApplyMemories(roster, found.Keys);
        return (_screen.Refresh(window), added, found.Count);
    }

    private async Task<bool> OpenStudentEnhanceAsync(GameWindow window, CancellationToken cancellationToken)
    {
        // 底栏「生徒」——禁止点左上角头像。
        TemplateProbeResult student = await _screen.WaitForProbeAsync(
            window, _studentNav,
            _config.RosterStudentNavTopLeft, _config.RosterStudentNavSize,
            cancellationToken, timeoutMs: 3500, matchThreshold: NavThreshold);
        if (!student.IsMatch)
        {
            _log($"扫描录入：未识别底栏生徒（最高 {student.Score:F3}），改用固定点。");
            // クエスト右侧约 +180px（1080p）。
            var fallback = new ConfigPoint(
                _config.SearchTopLeft.X + _config.FirstSearchSize.Width / 2 + 180,
                _config.SearchTopLeft.Y + _config.FirstSearchSize.Height / 2);
            if (fallback.X < 400 && fallback.Y < 200)
                fallback = new ConfigPoint(1335, 1005);
            await _screen.ClickAsync(window, fallback, "生徒(坐标)", cancellationToken);
        }
        else
        {
            if (student.Center.X < 400 && student.Center.Y < 200)
            {
                _log("扫描录入：生徒命中疑似左上角，拒绝点击。");
                return false;
            }
            _log($"扫描录入：点击生徒（{student.Score:F3}）。");
            await _screen.ClickScreenAsync(window, student.Center, cancellationToken);
        }

        await Task.Delay(1600, cancellationToken);
        window = _screen.Refresh(window);

        TemplateProbeResult enhance = await _screen.WaitForProbeAsync(
            window, _enhance,
            _config.RosterEnhanceTopLeft, _config.RosterEnhanceSize,
            cancellationToken, timeoutMs: 2500, matchThreshold: EnhanceThreshold);
        if (enhance.IsMatch)
        {
            _log($"扫描录入：点击キャラクター強化（{enhance.Score:F3}）。");
            await _screen.ClickScreenAsync(window, enhance.Center, cancellationToken);
        }
        else
        {
            RegionCapture left = _screen.CaptureRegion(
                window, _config.RosterEnhanceTopLeft, _config.RosterEnhanceSize);
            (double X, double Y, string Hit)? ocr = await DigitOcrService.TryLocatePhraseAsync(
                left.Image, EnhancePhrases, cancellationToken);
            if (ocr is { } phrase)
            {
                var screen = new System.Windows.Point(
                    left.ScreenRect.Left + phrase.X,
                    left.ScreenRect.Top + phrase.Y);
                _log($"扫描录入：OCR 命中「{phrase.Hit}」，点击。");
                await _screen.ClickScreenAsync(window, screen, cancellationToken);
            }
            else
            {
                _log($"扫描录入：未识别キャラクター強化（最高 {enhance.Score:F3}），改用固定点。");
                await _screen.ClickAsync(
                    window, _config.RosterEnhanceClick, "キャラクター強化(坐标)", cancellationToken);
            }
        }

        await Task.Delay(1800, cancellationToken);
        return true;
    }

    private async Task<bool> OpenMemoryAlbumAsync(GameWindow window, CancellationToken cancellationToken)
    {
        TemplateProbeResult item = await _screen.WaitForProbeAsync(
            window, _itemNav,
            _config.RosterItemNavTopLeft, _config.RosterItemNavSize,
            cancellationToken, timeoutMs: 3500, matchThreshold: NavThreshold);
        if (!item.IsMatch)
        {
            _log($"扫描录入：未识别底栏アイテム（最高 {item.Score:F3}），改用固定点。");
            await _screen.ClickAsync(
                window, _config.RosterItemNavClick, "アイテム(坐标)", cancellationToken);
        }
        else
        {
            _log($"扫描录入：点击アイテム（{item.Score:F3}）。");
            await _screen.ClickScreenAsync(window, item.Center, cancellationToken);
        }

        await Task.Delay(1500, cancellationToken);
        window = _screen.Refresh(window);

        // 在物品页左侧/中部找「メモリー」文案。
        RegionCapture tabRoi = _screen.CaptureRegion(
            window, _config.RosterMemoryTabTopLeft, _config.RosterMemoryTabSize);
        (double X, double Y, string Hit)? hit = await DigitOcrService.TryLocatePhraseAsync(
            tabRoi.Image, MemoryTabPhrases, cancellationToken);
        if (hit is { } phrase)
        {
            var screen = new System.Windows.Point(
                tabRoi.ScreenRect.Left + phrase.X,
                tabRoi.ScreenRect.Top + phrase.Y);
            _log($"扫描录入：OCR 命中「{phrase.Hit}」，点击进入。");
            await _screen.ClickScreenAsync(window, screen, cancellationToken);
            await Task.Delay(1600, cancellationToken);
            return true;
        }

        _log("扫描录入：OCR 未找到メモリー，改用固定点。");
        await _screen.ClickAsync(
            window, _config.RosterMemoryTabClick, "メモリー(坐标)", cancellationToken);
        await Task.Delay(1600, cancellationToken);
        return true;
    }

    private void ScanPage(
        GameWindow window,
        ConfigPoint topLeft,
        ConfigSize size,
        List<(int Id, TemplateMatcher Matcher)> matchers,
        Dictionary<int, double> found,
        double threshold,
        double[] scales,
        string label)
    {
        RegionCapture region = _screen.CaptureRegion(window, topLeft, size);
        // 缩小搜索图以加速全表匹配；头像相对位置仍可辨。
        int logicW = Math.Min(region.LogicalWidth, 960);
        int logicH = Math.Max(1, (int)Math.Round(region.LogicalHeight * (logicW / (double)region.LogicalWidth)));
        byte[] gray = TemplateMatcher.PrepareGray(region.Image, logicW, logicH);
        var pending = matchers.Where(m => !found.ContainsKey(m.Id)).ToArray();
        var hits = new System.Collections.Concurrent.ConcurrentDictionary<int, double>();
        Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, item =>
        {
            try
            {
                TemplateMatchResult match = item.Matcher.MatchMultiScalePrepared(
                    gray, logicW, logicH, scales);
                if (match.Score >= threshold)
                    hits[item.Id] = match.Score;
            }
            catch (ArgumentException)
            {
                // 模板大于搜索区时跳过。
            }
        });

        foreach (var kv in hits)
            found[kv.Key] = kv.Value;
        if (hits.Count > 0)
            _log($"扫描录入：{label}本页命中 {hits.Count}（例 {string.Join(",", hits.Keys.Take(6))}）。");
    }

    private static List<(int Id, TemplateMatcher Matcher)> LoadIdMatchers(
        string directory, IEnumerable<int> ids)
    {
        var list = new List<(int, TemplateMatcher)>();
        foreach (int id in ids.Distinct())
        {
            string path = Path.Combine(directory, $"{id}.png");
            if (!File.Exists(path))
                continue;
            try { list.Add((id, new TemplateMatcher(path))); }
            catch { /* 坏图跳过 */ }
        }
        return list;
    }

    private int ApplyCharacters(RosterData roster, RosterCatalog catalog, IEnumerable<int> ids)
    {
        int added = 0;
        RosterDefaults d = roster.Defaults;
        var rarity = catalog.Characters.ToDictionary(c => c.Id, c => c.DefaultRarity);
        foreach (int id in ids)
        {
            string key = id.ToString();
            if (roster.Characters.TryGetValue(key, out RosterCharacterEntry? existing))
            {
                existing.Owned = true;
                continue;
            }

            roster.Characters[key] = new RosterCharacterEntry
            {
                Owned = true,
                Level = d.CharacterLevel,
                Rarity = rarity.TryGetValue(id, out int r) ? Math.Max(r, 1) : 14,
                Affection = d.Affection,
                UniformSkillLevel = d.SkillLevel,
                ModHp = new RosterModuleEntry { Tier = d.ModTier, Level = d.ModLevel },
                ModAtk = new RosterModuleEntry { Tier = d.ModTier, Level = d.ModLevel },
                ModDef = new RosterModuleEntry { Tier = d.ModTier, Level = d.ModLevel },
            };
            added++;
        }
        return added;
    }

    private static int ApplyMemories(RosterData roster, IEnumerable<int> ids)
    {
        int added = 0;
        foreach (int id in ids)
        {
            string key = id.ToString();
            if (roster.Memories.TryGetValue(key, out RosterMemoryEntry? existing))
            {
                existing.Owned = true;
                continue;
            }

            roster.Memories[key] = new RosterMemoryEntry { Owned = true, Level = 1 };
            added++;
        }
        return added;
    }

    public static string? ResolveMemoryCardDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string vendor = Path.Combine(dir, "vendor", "Izanami-Lab", "data", "images", "memory_cards");
            if (Directory.Exists(vendor))
                return vendor;
            string shipped = Path.Combine(dir, "Assets", "MemoryCards");
            if (Directory.Exists(shipped))
                return shipped;
            dir = Directory.GetParent(dir)?.FullName;
        }

        string cwd = Path.Combine(Directory.GetCurrentDirectory(), "vendor", "Izanami-Lab", "data", "images", "memory_cards");
        return Directory.Exists(cwd) ? cwd : null;
    }
}
