using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using BetterMuv.Core;
using BetterMuv.Models;
using BetterMuv.Services.Roster;

namespace BetterMuv;

public partial class MainWindow
{
    private RosterData _roster = new();
    private RosterCatalog _rosterCatalog = new();
    private bool _suppressRosterUi;
    private int? _editingCharacterId;
    private int? _editingMemoryId;

    private sealed class RosterPickItem
    {
        public int Id { get; init; }
        public string Label { get; init; } = "";
        public override string ToString() => Label;
    }

    private void InitializeRosterPanel()
    {
        _rosterCatalog = RosterCatalogLoader.Load();
        _roster = RosterStore.Load();
        RefreshRosterUi();
    }

    private void ShowSettingsRosterButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRosterUi();
        ShowSettingsSection(SettingsSection.Roster);
    }

    private void RefreshRosterUi()
    {
        _suppressRosterUi = true;
        try
        {
            if (_rosterCatalog.Characters.Count == 0)
                _rosterCatalog = RosterCatalogLoader.Load(forceReload: true);
            _roster = RosterStore.Load();

            RosterDefaultLevelBox.Text = _roster.Defaults.CharacterLevel.ToString(CultureInfo.InvariantCulture);
            RosterDefaultAffectionBox.Text = _roster.Defaults.Affection.ToString(CultureInfo.InvariantCulture);
            RosterDefaultSkillBox.Text = _roster.Defaults.SkillLevel.ToString(CultureInfo.InvariantCulture);
            RosterDefaultModTierBox.Text = _roster.Defaults.ModTier.ToString(CultureInfo.InvariantCulture);
            RosterDefaultModLevelBox.Text = _roster.Defaults.ModLevel.ToString(CultureInfo.InvariantCulture);

            RefreshOwnedCharacterList();
            RefreshOwnedMemoryList();
            RefreshAddCharacterCombo();
            RefreshAddMemoryCombo();
            ClearCharacterDetail();
            ClearMemoryDetail();
            UpdateRosterStatusText();
        }
        finally
        {
            _suppressRosterUi = false;
        }
    }

    private void UpdateRosterStatusText()
    {
        int chars = RosterStore.GetOwnedCharacterIds(_roster).Count;
        int mems = RosterStore.GetOwnedMemoryIds(_roster).Count;
        RosterStatusText.Text =
            $"图鉴：角色 {_rosterCatalog.Characters.Count} / 回忆 {_rosterCatalog.Memories.Count}　已录入：角色 {chars}、回忆 {mems}　数据：{RosterStore.RosterPath}";
    }

    private void RefreshOwnedCharacterList()
    {
        var selectedId = (RosterOwnedCharacterList.SelectedItem as RosterPickItem)?.Id;
        var items = new List<RosterPickItem>();
        foreach (var id in RosterStore.GetOwnedCharacterIds(_roster))
        {
            var cat = _rosterCatalog.Characters.FirstOrDefault(c => c.Id == id);
            string label = cat is null
                ? id.ToString(CultureInfo.InvariantCulture)
                : (string.IsNullOrWhiteSpace(cat.ShortName) ? $"{cat.Name} ({id})" : $"{cat.ShortName} ({id})");
            items.Add(new RosterPickItem { Id = id, Label = label });
        }

        RosterOwnedCharacterList.ItemsSource = items;
        if (selectedId is int sid)
        {
            var match = items.FirstOrDefault(i => i.Id == sid);
            if (match is not null)
                RosterOwnedCharacterList.SelectedItem = match;
        }
    }

    private void RefreshOwnedMemoryList()
    {
        var selectedId = (RosterOwnedMemoryList.SelectedItem as RosterPickItem)?.Id;
        var items = new List<RosterPickItem>();
        foreach (var id in RosterStore.GetOwnedMemoryIds(_roster))
        {
            var cat = _rosterCatalog.Memories.FirstOrDefault(m => m.Id == id);
            string label = cat is null
                ? id.ToString(CultureInfo.InvariantCulture)
                : $"{cat.Name} ★{cat.Rarity} ({id})";
            items.Add(new RosterPickItem { Id = id, Label = label });
        }

        RosterOwnedMemoryList.ItemsSource = items;
        if (selectedId is int sid)
        {
            var match = items.FirstOrDefault(i => i.Id == sid);
            if (match is not null)
                RosterOwnedMemoryList.SelectedItem = match;
        }
    }

    private void RefreshAddCharacterCombo()
    {
        string filter = (RosterCharacterFilterBox.Text ?? "").Trim();
        var owned = new HashSet<int>(RosterStore.GetOwnedCharacterIds(_roster));
        IEnumerable<RosterCatalogCharacter> q = _rosterCatalog.Characters.Where(c => !owned.Contains(c.Id));
        if (!string.IsNullOrEmpty(filter))
        {
            q = q.Where(c =>
                c.Id.ToString(CultureInfo.InvariantCulture).Contains(filter, StringComparison.OrdinalIgnoreCase)
                || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(c.ShortName) && c.ShortName.Contains(filter, StringComparison.OrdinalIgnoreCase)));
        }

        var items = q
            .OrderBy(c => c.ShortName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new RosterPickItem { Id = c.Id, Label = c.DisplayName })
            .Take(200)
            .ToList();
        RosterAddCharacterCombo.ItemsSource = items;
        if (items.Count > 0)
            RosterAddCharacterCombo.SelectedIndex = 0;
        else
            RosterAddCharacterCombo.SelectedIndex = -1;
    }

    private void RefreshAddMemoryCombo()
    {
        string filter = (RosterMemoryFilterBox.Text ?? "").Trim();
        var owned = new HashSet<int>(RosterStore.GetOwnedMemoryIds(_roster));
        IEnumerable<RosterCatalogMemory> q = _rosterCatalog.Memories.Where(m => !owned.Contains(m.Id));
        if (!string.IsNullOrEmpty(filter))
        {
            q = q.Where(m =>
                m.Id.ToString(CultureInfo.InvariantCulture).Contains(filter, StringComparison.OrdinalIgnoreCase)
                || m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        var items = q
            .OrderByDescending(m => m.Rarity)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new RosterPickItem { Id = m.Id, Label = m.DisplayName })
            .Take(200)
            .ToList();
        RosterAddMemoryCombo.ItemsSource = items;
        if (items.Count > 0)
            RosterAddMemoryCombo.SelectedIndex = 0;
        else
            RosterAddMemoryCombo.SelectedIndex = -1;
    }

    private void RosterCharacterFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressRosterUi) return;
        RefreshAddCharacterCombo();
    }

    private void RosterMemoryFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressRosterUi) return;
        RefreshAddMemoryCombo();
    }

    private void RosterAddCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryResolvePick(RosterAddCharacterCombo, out int id))
        {
            MessageBox.Show(this, "请先从列表选择要添加的角色。", "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ReadDefaultsFromUi();
        string key = id.ToString(CultureInfo.InvariantCulture);
        var cat = _rosterCatalog.Characters.FirstOrDefault(c => c.Id == id);
        var d = _roster.Defaults;
        _roster.Characters[key] = new RosterCharacterEntry
        {
            Owned = true,
            Level = d.CharacterLevel,
            Rarity = Math.Max(cat?.DefaultRarity ?? 1, 14),
            Affection = d.Affection,
            UniformSkillLevel = d.SkillLevel,
            ModHp = new RosterModuleEntry { Tier = d.ModTier, Level = d.ModLevel },
            ModAtk = new RosterModuleEntry { Tier = d.ModTier, Level = d.ModLevel },
            ModDef = new RosterModuleEntry { Tier = d.ModTier, Level = d.ModLevel },
        };
        PersistRoster(quiet: true);
        RefreshOwnedCharacterList();
        RefreshAddCharacterCombo();
        SelectOwnedCharacter(id);
        UpdateRosterStatusText();
    }

    private void RosterRemoveCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        if (RosterOwnedCharacterList.SelectedItem is not RosterPickItem item)
            return;
        _roster.Characters.Remove(item.Id.ToString(CultureInfo.InvariantCulture));
        PersistRoster(quiet: true);
        ClearCharacterDetail();
        RefreshOwnedCharacterList();
        RefreshAddCharacterCombo();
        UpdateRosterStatusText();
    }

    private void RosterOwnedCharacterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRosterUi) return;
        if (RosterOwnedCharacterList.SelectedItem is not RosterPickItem item)
        {
            ClearCharacterDetail();
            return;
        }

        LoadCharacterDetail(item.Id);
    }

    private void SelectOwnedCharacter(int id)
    {
        if (RosterOwnedCharacterList.ItemsSource is IEnumerable<RosterPickItem> items)
        {
            var match = items.FirstOrDefault(i => i.Id == id);
            if (match is not null)
                RosterOwnedCharacterList.SelectedItem = match;
        }
    }

    private void LoadCharacterDetail(int id)
    {
        string key = id.ToString(CultureInfo.InvariantCulture);
        if (!_roster.Characters.TryGetValue(key, out var entry))
        {
            ClearCharacterDetail();
            return;
        }

        _editingCharacterId = id;
        RosterCharacterDetailPanel.IsEnabled = true;
        var cat = _rosterCatalog.Characters.FirstOrDefault(c => c.Id == id);
        RosterCharacterDetailTitle.Text = cat?.DisplayName ?? $"角色 {id}";
        RosterCharLevelBox.Text = entry.Level.ToString(CultureInfo.InvariantCulture);
        RosterCharRarityBox.Text = entry.Rarity.ToString(CultureInfo.InvariantCulture);
        RosterCharAffectionBox.Text = entry.Affection.ToString(CultureInfo.InvariantCulture);
        RosterCharSkillBox.Text = entry.UniformSkillLevel.ToString(CultureInfo.InvariantCulture);
        RosterModHpTierBox.Text = entry.ModHp.Tier.ToString(CultureInfo.InvariantCulture);
        RosterModHpLevelBox.Text = entry.ModHp.Level.ToString(CultureInfo.InvariantCulture);
        RosterModAtkTierBox.Text = entry.ModAtk.Tier.ToString(CultureInfo.InvariantCulture);
        RosterModAtkLevelBox.Text = entry.ModAtk.Level.ToString(CultureInfo.InvariantCulture);
        RosterModDefTierBox.Text = entry.ModDef.Tier.ToString(CultureInfo.InvariantCulture);
        RosterModDefLevelBox.Text = entry.ModDef.Level.ToString(CultureInfo.InvariantCulture);
        RosterCharSkillMapBox.Text = string.Join(",",
            entry.SkillLevels.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));
        if (cat?.SkillIds is { Count: > 0 })
            RosterCharSkillHintText.Text = "图鉴技能 ID：" + string.Join(", ", cat.SkillIds);
        else
            RosterCharSkillHintText.Text = "图鉴中无该角色技能列表。";
    }

    private void ClearCharacterDetail()
    {
        _editingCharacterId = null;
        RosterCharacterDetailPanel.IsEnabled = false;
        RosterCharacterDetailTitle.Text = "选择角色以编辑";
        RosterCharLevelBox.Text = "";
        RosterCharRarityBox.Text = "";
        RosterCharAffectionBox.Text = "";
        RosterCharSkillBox.Text = "";
        RosterModHpTierBox.Text = "";
        RosterModHpLevelBox.Text = "";
        RosterModAtkTierBox.Text = "";
        RosterModAtkLevelBox.Text = "";
        RosterModDefTierBox.Text = "";
        RosterModDefLevelBox.Text = "";
        RosterCharSkillMapBox.Text = "";
        RosterCharSkillHintText.Text = "";
    }

    private void RosterApplyCharacterDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editingCharacterId is not int id)
            return;
        string key = id.ToString(CultureInfo.InvariantCulture);
        if (!_roster.Characters.TryGetValue(key, out var entry))
            return;

        entry.Owned = true;
        entry.Level = ParseInt(RosterCharLevelBox.Text, entry.Level);
        entry.Rarity = ParseInt(RosterCharRarityBox.Text, entry.Rarity);
        entry.Affection = ParseInt(RosterCharAffectionBox.Text, entry.Affection);
        entry.UniformSkillLevel = ParseInt(RosterCharSkillBox.Text, entry.UniformSkillLevel);
        entry.ModHp.Tier = ParseInt(RosterModHpTierBox.Text, entry.ModHp.Tier);
        entry.ModHp.Level = ParseInt(RosterModHpLevelBox.Text, entry.ModHp.Level);
        entry.ModAtk.Tier = ParseInt(RosterModAtkTierBox.Text, entry.ModAtk.Tier);
        entry.ModAtk.Level = ParseInt(RosterModAtkLevelBox.Text, entry.ModAtk.Level);
        entry.ModDef.Tier = ParseInt(RosterModDefTierBox.Text, entry.ModDef.Tier);
        entry.ModDef.Level = ParseInt(RosterModDefLevelBox.Text, entry.ModDef.Level);
        entry.SkillLevels = ParseSkillMap(RosterCharSkillMapBox.Text);
        PersistRoster(quiet: false);
        UpdateRosterStatusText();
    }

    private void RosterAddMemoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryResolvePick(RosterAddMemoryCombo, out int id))
        {
            MessageBox.Show(this, "请先从列表选择要添加的回忆。", "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string key = id.ToString(CultureInfo.InvariantCulture);
        _roster.Memories[key] = new RosterMemoryEntry { Owned = true, Level = 1 };
        PersistRoster(quiet: true);
        RefreshOwnedMemoryList();
        RefreshAddMemoryCombo();
        SelectOwnedMemory(id);
        UpdateRosterStatusText();
    }

    private void RosterRemoveMemoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (RosterOwnedMemoryList.SelectedItem is not RosterPickItem item)
            return;
        _roster.Memories.Remove(item.Id.ToString(CultureInfo.InvariantCulture));
        PersistRoster(quiet: true);
        ClearMemoryDetail();
        RefreshOwnedMemoryList();
        RefreshAddMemoryCombo();
        UpdateRosterStatusText();
    }

    private void RosterOwnedMemoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRosterUi) return;
        if (RosterOwnedMemoryList.SelectedItem is not RosterPickItem item)
        {
            ClearMemoryDetail();
            return;
        }

        LoadMemoryDetail(item.Id);
    }

    private void SelectOwnedMemory(int id)
    {
        if (RosterOwnedMemoryList.ItemsSource is IEnumerable<RosterPickItem> items)
        {
            var match = items.FirstOrDefault(i => i.Id == id);
            if (match is not null)
                RosterOwnedMemoryList.SelectedItem = match;
        }
    }

    private void LoadMemoryDetail(int id)
    {
        string key = id.ToString(CultureInfo.InvariantCulture);
        if (!_roster.Memories.TryGetValue(key, out var entry))
        {
            ClearMemoryDetail();
            return;
        }

        _editingMemoryId = id;
        RosterMemoryDetailPanel.IsEnabled = true;
        var cat = _rosterCatalog.Memories.FirstOrDefault(m => m.Id == id);
        RosterMemoryDetailTitle.Text = cat?.DisplayName ?? $"回忆 {id}";
        RosterMemoryLevelBox.Text = entry.Level.ToString(CultureInfo.InvariantCulture);
    }

    private void ClearMemoryDetail()
    {
        _editingMemoryId = null;
        RosterMemoryDetailPanel.IsEnabled = false;
        RosterMemoryDetailTitle.Text = "选择回忆以编辑";
        RosterMemoryLevelBox.Text = "";
    }

    private void RosterApplyMemoryDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editingMemoryId is not int id)
            return;
        string key = id.ToString(CultureInfo.InvariantCulture);
        if (!_roster.Memories.TryGetValue(key, out var entry))
            return;
        entry.Owned = true;
        entry.Level = Math.Max(1, ParseInt(RosterMemoryLevelBox.Text, entry.Level));
        PersistRoster(quiet: false);
        UpdateRosterStatusText();
    }

    private void RosterSaveButton_Click(object sender, RoutedEventArgs e)
    {
        ReadDefaultsFromUi();
        if (_editingCharacterId is int cid)
            RosterApplyCharacterDetailButton_Click(sender, e);
        if (_editingMemoryId is int)
            RosterApplyMemoryDetailButton_Click(sender, e);
        PersistRoster(quiet: false);
        UpdateRosterStatusText();
    }

    private void RosterSyncPreferredButton_Click(object sender, RoutedEventArgs e)
    {
        ReadDefaultsFromUi();
        PersistRoster(quiet: true);
        var ids = RosterStore.GetOwnedCharacterIds(_roster).ToList();
        if (ids.Count == 0)
        {
            MessageBox.Show(this, "还没有已拥有角色，请先添加。", "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            AutomationConfig config = ConfigStore.Load();
            config.FormationPreferredCharacterIds = ids;
            ConfigStore.Save(config);
            MessageBox.Show(this,
                $"已将 {ids.Count} 个角色 ID 写入编成优先列表。\n可在自动编成开启后按此顺序匹配头像。",
                "角色与回忆",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "同步失败：" + ex.Message, "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RosterOpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = Path.GetDirectoryName(RosterStore.RosterPath)!;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开目录：" + ex.Message, "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private CancellationTokenSource? _rosterScanCancellation;

    private async void RosterScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null || _isPaused)
        {
            MessageBox.Show(this, "请先停止当前任务，再扫描录入。", "扫描录入",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_rosterScanCancellation is not null)
        {
            _rosterScanCancellation.Cancel();
            AppendLog("扫描录入：正在停止…");
            return;
        }

        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("pipeline"))
            return;

        RosterImportSnapshotButton.IsEnabled = false;
        RosterScanButton.Content = "停止扫描";
        RosterStatusText.Text = "正在扫描录入（可再点「停止扫描」）…";
        _rosterScanCancellation = new CancellationTokenSource();
        CancellationToken token = _rosterScanCancellation.Token;
        try
        {
            AppendLog("扫描录入：开始。");
            var automation = new RosterScanAutomation(ConfigStore.Load(), AppendLog);
            TaskRunResult result = await automation.RunOnceAsync(token);
            RefreshRosterUi();
            if (result.Ok)
            {
                AppendLog("扫描录入：成功 — " + (result.Detail ?? ""));
                MessageBox.Show(this,
                    "扫描完成。\n" + (result.Detail ?? "") +
                    "\n\n等级等数值用了默认值，可在列表里微调；完整养成数据仍建议抓包导入。",
                    "扫描录入", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                AppendLog("扫描录入：失败 — " + (result.Detail ?? result.ToString()));
                MessageBox.Show(this,
                    "扫描未完成：\n" + (result.Detail ?? "未知错误"),
                    "扫描录入", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("扫描录入：已取消。");
        }
        catch (Exception ex)
        {
            AppendLog("扫描录入错误：" + ex.Message);
            MessageBox.Show(this, "扫描失败：" + ex.Message, "扫描录入",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _rosterScanCancellation?.Dispose();
            _rosterScanCancellation = null;
            RosterScanButton.Content = "扫描录入";
            RosterScanButton.IsEnabled = true;
            RosterImportSnapshotButton.IsEnabled = true;
            UpdateRosterStatusText();
        }
    }

    private async void RosterImportSnapshotButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择油猴抓包快照",
            Filter = "MGG 快照 (*.mggraw.json;*.json)|*.mggraw.json;*.json|HAR (*.har)|*.har|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        string downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads))
            dlg.InitialDirectory = downloads;

        if (dlg.ShowDialog(this) != true)
            return;

        RosterImportSnapshotButton.IsEnabled = false;
        RosterStatusText.Text = "正在解析快照…";
        try
        {
            var client = new RosterImportClient(log: msg => AppendLog(msg));
            if (!client.IsAvailable)
            {
                MessageBox.Show(this,
                    "找不到 Izanami 导入桥（vendor/Izanami-Lab + tools/IzanamiBridge/import_roster.py）。",
                    "导入抓包快照", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RosterImportResult result = await client.ImportAsync(dlg.FileName);
            if (!result.Ok || result.Roster is null)
            {
                MessageBox.Show(this,
                    result.Message ?? "解析失败。",
                    "导入抓包快照", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _roster = result.Roster;
            RosterStore.Save(_roster);
            RosterStore.ExportIzanamiCharConfig(_roster, _rosterCatalog);
            RefreshRosterUi();

            int chars = RosterStore.GetOwnedCharacterIds(_roster).Count;
            int mems = RosterStore.GetOwnedMemoryIds(_roster).Count;
            string account = "";
            if (result.Account is not null &&
                result.Account.TryGetValue("name", out var nameEl) &&
                nameEl.ValueKind == System.Text.Json.JsonValueKind.String)
                account = nameEl.GetString() ?? "";

            string warn = result.Warnings is { Count: > 0 }
                ? $"\n警告 {result.Warnings.Count} 条（详见日志）。"
                : "";
            if (result.Warnings is { Count: > 0 })
            {
                foreach (string w in result.Warnings.Take(30))
                    AppendLog("图鉴导入警告：" + w);
            }

            MessageBox.Show(this,
                $"已导入{(string.IsNullOrEmpty(account) ? "" : "账号「" + account + "」")}：角色 {chars}、回忆 {mems}。{warn}\n\n已写入 roster.json 并导出 Izanami 配置。",
                "导入抓包快照",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppendLog("图鉴导入失败：" + ex.Message);
            MessageBox.Show(this, "导入失败：" + ex.Message, "导入抓包快照", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            RosterImportSnapshotButton.IsEnabled = true;
            UpdateRosterStatusText();
        }
    }

    private void RosterOpenUserScriptButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = ResolveUserScriptPath();
            if (path is null || !File.Exists(path))
            {
                MessageBox.Show(this, "找不到 mgg-capture.user.js。", "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开脚本：" + ex.Message, "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RosterOpenDownloadsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloads);
            Process.Start(new ProcessStartInfo("explorer.exe", downloads) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开下载目录：" + ex.Message, "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string? ResolveUserScriptPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string inOutput = Path.Combine(baseDir, "Assets", "Roster", "mgg-capture.user.js");
        if (File.Exists(inOutput))
            return inOutput;

        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            string p = Path.Combine(dir.FullName, "Assets", "Roster", "mgg-capture.user.js");
            if (File.Exists(p))
                return p;
            p = Path.Combine(dir.FullName, "tools", "IzanamiBridge", "mgg-capture.user.js");
            if (File.Exists(p))
                return p;
        }

        return null;
    }

    private void ReadDefaultsFromUi()
    {
        _roster.Defaults.CharacterLevel = ParseInt(RosterDefaultLevelBox.Text, _roster.Defaults.CharacterLevel);
        _roster.Defaults.Affection = ParseInt(RosterDefaultAffectionBox.Text, _roster.Defaults.Affection);
        _roster.Defaults.SkillLevel = ParseInt(RosterDefaultSkillBox.Text, _roster.Defaults.SkillLevel);
        _roster.Defaults.ModTier = ParseInt(RosterDefaultModTierBox.Text, _roster.Defaults.ModTier);
        _roster.Defaults.ModLevel = ParseInt(RosterDefaultModLevelBox.Text, _roster.Defaults.ModLevel);
    }

    private void PersistRoster(bool quiet)
    {
        try
        {
            RosterStore.Save(_roster);
            RosterStore.ExportIzanamiCharConfig(_roster, _rosterCatalog);
            if (!quiet)
                RosterStatusText.Text = $"已保存。角色 {RosterStore.GetOwnedCharacterIds(_roster).Count}、回忆 {RosterStore.GetOwnedMemoryIds(_roster).Count} → {RosterStore.RosterPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "角色与回忆", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool TryResolvePick(ComboBox combo, out int id)
    {
        id = 0;
        if (combo.SelectedItem is RosterPickItem pick)
        {
            id = pick.Id;
            return true;
        }

        string text = (combo.Text ?? "").Trim();
        if (string.IsNullOrEmpty(text))
            return false;

        // 允许直接输入数字 ID
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
            return true;

        // 从 DisplayName 末尾 (id) 解析
        int open = text.LastIndexOf('(');
        int close = text.LastIndexOf(')');
        if (open >= 0 && close > open
            && int.TryParse(text.AsSpan(open + 1, close - open - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
            return true;

        return false;
    }

    private static int ParseInt(string? text, int fallback)
    {
        if (int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            return v;
        return fallback;
    }

    private static Dictionary<string, int> ParseSkillMap(string? text)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
            return map;
        foreach (string part in text.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            string sid = part[..eq].Trim();
            string lv = part[(eq + 1)..].Trim();
            if (sid.Length == 0 || !int.TryParse(lv, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
                continue;
            map[sid] = level;
        }

        return map;
    }
}
