using BetterMuv.Services;

namespace BetterMuv.Core;

/// <summary>
/// 在「クエスト準備 → 編成」页按角色 ID 换人。
/// 流程：点站位进編成 → 一括解除 → 在右侧名册匹配头像并点选 → 決定。
/// </summary>
public sealed class FormationEditor
{
    private const double TitleThreshold = 0.72;
    private const double ButtonThreshold = 0.70;
    private const double AvatarThreshold = 0.55;
    private const int RosterScrollAttempts = 12;

    private readonly AutomationConfig _config;
    private readonly ScreenAutomation _screen;
    private readonly Action<string> _log;
    private readonly TemplateMatcher _title;
    private readonly TemplateMatcher _confirm;
    private readonly TemplateMatcher _clearAll;

    public FormationEditor(AutomationConfig config, Action<string> log)
    {
        _config = config;
        _log = log;
        _screen = new ScreenAutomation(config, log);
        _title = TemplateAssets.Load("formation-title.png");
        _confirm = TemplateAssets.Load("formation-confirm.png");
        _clearAll = TemplateAssets.Load("formation-clear-all.png");
    }

    /// <summary>
    /// 在出击准备页把编队换成 <paramref name="characterIds"/>（最多 6，null 跳过）。
    /// 成功后回到クエスト準備（可见出撃）。
    /// </summary>
    public async Task<bool> ApplyOnPrepareScreenAsync(
        GameWindow window,
        IReadOnlyList<int?> characterIds,
        CancellationToken cancellationToken)
    {
        int[] ids = characterIds
            .Where(id => id is > 0)
            .Select(id => id!.Value)
            .Distinct()
            .Take(6)
            .ToArray();
        if (ids.Length == 0)
        {
            _log("编成：未提供角色 ID，跳过换人。");
            return false;
        }

        string? avatarDir = ResolveAvatarDirectory();
        if (avatarDir is null)
        {
            _log("编成：找不到 Izanami 头像目录（vendor/.../avatars），无法按 ID 识别。");
            return false;
        }

        window = await OpenFormationEditorAsync(window, cancellationToken);
        if (!await IsFormationEditorAsync(window, cancellationToken))
        {
            _log("编成：未能进入「編成」页。");
            return false;
        }

        await TryClearAllAsync(window, cancellationToken);
        window = _screen.Refresh(window);

        int placed = 0;
        for (int i = 0; i < ids.Length && i < _config.FormationSlotClicks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int charId = ids[i];
            string avatarPath = Path.Combine(avatarDir, $"{charId}.png");
            if (!File.Exists(avatarPath))
            {
                _log($"编成：缺头像 {charId}.png，跳过该位。");
                continue;
            }

            ConfigPoint slot = _config.FormationSlotClicks[i];
            window = await _screen.ClickAsync(window, slot, $"编成站位{i + 1}", cancellationToken);
            await Task.Delay(400, cancellationToken);

            if (!await TryPickCharacterAsync(window, charId, avatarPath, cancellationToken))
            {
                _log($"编成：名册中未找到角色 {charId}，继续下一位。");
                continue;
            }

            placed++;
            await Task.Delay(500, cancellationToken);
            window = _screen.Refresh(window);
        }

        if (!await ConfirmAsync(window, cancellationToken))
        {
            _log("编成：未点到「決定」，换人可能未保存。");
            return false;
        }

        _log($"编成：已确认，成功点选 {placed}/{ids.Length} 人。");
        await Task.Delay(800, cancellationToken);
        return placed > 0;
    }

    private async Task<GameWindow> OpenFormationEditorAsync(
        GameWindow window, CancellationToken cancellationToken)
    {
        if (await IsFormationEditorAsync(window, cancellationToken))
            return window;

        // クエスト準備页点前排左位进入編成（实机校准）。
        window = await _screen.ClickAsync(
            window, _config.FormationPrepareEntryClick, "编成入口（站位）", cancellationToken);
        await Task.Delay(900, cancellationToken);
        return _screen.Refresh(window);
    }

    private async Task<bool> IsFormationEditorAsync(GameWindow window, CancellationToken cancellationToken)
    {
        TemplateProbeResult title = await _screen.ProbeAsync(
            window, _title,
            _config.FormationTitleTopLeft, _config.FormationTitleSize,
            cancellationToken, TitleThreshold);
        return title.IsMatch;
    }

    private async Task TryClearAllAsync(GameWindow window, CancellationToken cancellationToken)
    {
        TemplateProbeResult clear = await _screen.ProbeAsync(
            window, _clearAll,
            _config.FormationClearAllTopLeft, _config.FormationClearAllSize,
            cancellationToken, ButtonThreshold);
        if (!clear.IsMatch)
        {
            _log($"编成：未识别「一括解除」（最高 {clear.Score:F3}），改点固定坐标。");
            await _screen.ClickAsync(
                window, _config.FormationClearAllClick, "一括解除（兜底）", cancellationToken);
        }
        else
            await _screen.ClickProbeAsync(window, clear, "一括解除", cancellationToken, 600);

        await Task.Delay(700, cancellationToken);
    }

    private async Task<bool> ConfirmAsync(GameWindow window, CancellationToken cancellationToken)
    {
        window = _screen.Refresh(window);
        TemplateProbeResult confirm = await _screen.WaitForProbeAsync(
            window, _confirm,
            _config.FormationConfirmTopLeft, _config.FormationConfirmSize,
            cancellationToken, timeoutMs: 4000, matchThreshold: ButtonThreshold);
        if (!confirm.IsMatch)
        {
            await _screen.ClickAsync(
                window, _config.FormationConfirmClick, "決定（兜底）", cancellationToken);
            await Task.Delay(700, cancellationToken);
            return true;
        }

        await _screen.ClickProbeAsync(window, confirm, "決定", cancellationToken, 700);
        return true;
    }

    private async Task<bool> TryPickCharacterAsync(
        GameWindow window,
        int charId,
        string avatarPath,
        CancellationToken cancellationToken)
    {
        var matcher = new TemplateMatcher(avatarPath);
        for (int scroll = 0; scroll <= RosterScrollAttempts; scroll++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            window = _screen.Refresh(window);
            RegionCapture roster = _screen.CaptureRegion(
                window, _config.FormationRosterTopLeft, _config.FormationRosterSize);

            // 头像素材约为逻辑尺寸；TemplateMatcher 按 4K 再 /2，故用多尺度补偿。
            TemplateMatchResult match = matcher.MatchMultiScale(
                roster.Image,
                roster.LogicalWidth,
                roster.LogicalHeight,
                1.8, 2.2, 2.6, 3.0, 3.4);

            if (match.Score >= AvatarThreshold)
            {
                int cx = _config.FormationRosterTopLeft.X + match.X + match.Width / 2;
                int cy = _config.FormationRosterTopLeft.Y + match.Y + match.Height / 2;
                _log($"编成：找到 {charId}（{match.Score:F3}）@1080p({cx},{cy})"
                    + (scroll > 0 ? $"，已滚 {scroll} 次" : ""));
                await _screen.ClickAsync(
                    window, new ConfigPoint(cx, cy), $"选角色{charId}", cancellationToken);
                return true;
            }

            if (scroll == RosterScrollAttempts)
                break;

            await _screen.WheelAsync(
                window,
                _config.FormationRosterScrollClick,
                wheelNotches: -3,
                reason: $"编成名册下滚找 {charId}",
                cancellationToken);
            await Task.Delay(350, cancellationToken);
        }

        _log($"编成：滚完名册仍未见 {charId}（阈值 {AvatarThreshold:F2}）。");
        return false;
    }

    public static string? ResolveAvatarDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            string vendor = Path.Combine(dir, "vendor", "Izanami-Lab", "data", "images", "avatars");
            if (Directory.Exists(vendor))
                return vendor;
            string shipped = Path.Combine(dir, "Assets", "Avatars");
            if (Directory.Exists(shipped))
                return shipped;
            dir = Directory.GetParent(dir)?.FullName;
        }

        string cwd = Path.Combine(Directory.GetCurrentDirectory(), "vendor", "Izanami-Lab", "data", "images", "avatars");
        return Directory.Exists(cwd) ? cwd : null;
    }
}
