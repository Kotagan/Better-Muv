using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BetterMuv.Core;
using BetterMuv.Services;
using BetterMuv.Services.ChildSession;
using Microsoft.Win32;

namespace BetterMuv;

public partial class MainWindow : Window
{
    private bool _loadingRunWindows;
    private static readonly IReadOnlyDictionary<string, string> TreasureNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["diamond"] = "钻石", ["skull"] = "骷髅", ["sparkle"] = "闪光",
            ["shield"] = "盾", ["sword"] = "剑", ["heart"] = "心", ["shoe"] = "鞋子"
        };

    private readonly GameCaptureSession _captureSession;
    private readonly DiagnosticTaskSession _diagnosticSession = new();
    private bool _resumeDiagnosticTask;
    private readonly string _configPath = ConfigStore.EnsureUserConfigPath();
    private readonly object _logFileLock = new();
    private string _sessionLogPath = ConfigStore.EnsureLogFilePath();
    private CancellationTokenSource? _runCancellation;
    /// <summary>执行任务前启动截图器/过标题的可取消令牌（Stop 可打断，避免开局假死）。</summary>
    private CancellationTokenSource? _captureBootstrapCts;
    private bool _pauseRequested;
    private bool _isPaused;
    /// <summary>用户点停止/热键停止：打断整条一条龙，跳过冗长恢复。</summary>
    private bool _userStopRequested;
    private bool _isLogDrawerOpen;
    private double? _widthBeforeLogDrawer;
    private const double LogDrawerWidth = 360;
    private const string FluentPlay = "\uE768";
    private const string FluentPause = "\uE769";
    private const string FluentStop = "\uE71A";
    private enum ActiveTask { None, Maze, MainQuest, HardMainQuest, DailyShop, DailyFreeGift, DailyExercises, DailySimulationTower, DailyActivity, ActivityMissions, DailyMgArena, DailyMissions, DailyCircle, DailyHarvest, DailyFreeBoost, Redeem, Pipeline }
    private ActiveTask _activeTask = ActiveTask.None;
    private readonly List<string> _pipelineQueue = [];
    private int _pipelineIndex;
    private bool _suppressPipelineToggle;
    private bool _suppressMazeRunLimit;
    private Point _taskDragStart;
    private Border? _taskDragSource;
    private bool _taskDragPending;

    public MainWindow()
    {
        InitializeComponent();
        _captureSession = new GameCaptureSession(AppendLog);
        InitializeShopPanel();
        InitializeMazeRunLimitCombo();
        InitializeRedemptionPanel();
        InitializeRosterPanel();
        LoadSettings();
        LoadRunWindows();
        SetPage(Page.Home);
        try
        {
            AutomationConfig config = ConfigStore.Load();
            LocalDataRetention.CleanupOlderThanDays(
                LocalDataRetention.RetainDays,
                ConfigStore.LogsDirectory,
                ConfigStore.ResolveDiagnosticRoot(config.DiagnosticDirectory));
        }
        catch { /* 启动清理静默失败 */ }

        string version = GetAppVersion();
        string title = AppInstance.IsChildSession
            ? $"Better-Muv {version} · 桌面分身"
            : $"Better-Muv {version} · 更好的 MuvLuv Girls Garden";
        Title = title;
        TitleBarText.Text = title;
        if (AppInstance.IsChildSession && DesktopCloneCard is not null)
            DesktopCloneCard.Visibility = Visibility.Collapsed;
        AppendLog("版本：" + version);
        AppendLog("配置文件：" + _configPath);
        AppendLog("等待启动截图器。");
        App.AttachChildSessionLogger(AppendLog);
        if (AppInstance.IsChildSession)
            App.AttachChildSessionTaskHandler(HandleChildSessionTaskCommand);
        ContentRendered += MainWindow_ContentRendered;
    }

    private static string GetAppVersion()
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        string? informational =
            asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // start.bat 注入 {csproj Version}+local-yyyyMMdd-HHmmss，保留 stamp 方便确认是刚编的。
            int plus = informational.IndexOf('+');
            if (plus >= 0)
            {
                string core = informational[..plus];
                string meta = informational[(plus + 1)..];
                if (meta.StartsWith("local-", StringComparison.OrdinalIgnoreCase))
                    return $"{core} · {meta}";
                return core;
            }

            return informational;
        }

        Version? v = asm.GetName().Version;
        return v is null ? "?" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private async void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= MainWindow_ContentRendered;
        await CheckForUpdatesOnStartupAsync();

        if (AppInstance.ShouldOpenChildSession && AppInstance.IsRoot)
        {
            AppInstance.ClearOpenChildSessionRequest();
            ChildSessionService? childService = App.SharedChildSessionService;
            if (childService is not null)
            {
                AppendLog("已以管理员权限重启，正在自动启动桌面分身。");
                await childService.ShowWindowAndStartAsync();
            }
        }

        if (AppInstance.AutoStartPipeline)
        {
            await RunCliAutostartPipelineAsync();
            return;
        }

        if (!string.Equals(Environment.GetEnvironmentVariable("BETTER_MUV_AUTO_MAIN_QUEST"), "1", StringComparison.Ordinal))
            return;
        AppendLog("调试模式：自动启动主线任务。");
        SetPage(Page.Execute);
        try
        {
            if (!_captureSession.IsRunning)
                await _captureSession.StartAsync(ConfigStore.Load(), CancellationToken.None);
            UpdateCaptureUi();
            await StartMainQuestAsync();
        }
        catch (Exception ex)
        {
            AppendLog("调试自动启动失败：" + ex.Message);
        }
    }

    /// <summary>千机链 / 命令行：无弹窗启动一条龙，结束后按 -c/-q 关游戏、退出。</summary>
    private async Task RunCliAutostartPipelineAsync()
    {
        AppendLog("命令行调度：自动启动一条龙"
            + (AppInstance.CloseGameAfterRun ? "（结束后关游戏）" : "")
            + (AppInstance.QuitAfterRun ? "（结束后退出）" : "")
            + "。");
        try
        {
            SetPage(Page.Execute);
            OpenLogDrawer();
            PersistPipelineSelectionFromUi();
            if (!await EnsureCaptureForRunAsync("pipeline"))
            {
                AppendLog("命令行调度：截图器/游戏未就绪，结束。");
                return;
            }

            await StartPipelineAsync();
        }
        catch (Exception ex)
        {
            AppendLog("命令行调度失败：" + ex.GetBaseException().Message);
        }
        finally
        {
            await CompleteCliAutostartAsync();
        }
    }

    private async Task CompleteCliAutostartAsync()
    {
        if (AppInstance.CloseGameAfterRun)
        {
            try
            {
                AppendLog("命令行调度：正在关闭游戏…");
                await GameProcessCloser.CloseAsync(ConfigStore.Load(), AppendLog, CancellationToken.None);
            }
            catch (Exception ex)
            {
                AppendLog("命令行调度：关闭游戏失败 — " + ex.Message);
            }
        }

        if (!AppInstance.QuitAfterRun)
            return;

        AppendLog("命令行调度：退出程序。");
        try
        {
            await Task.Delay(400);
            Application.Current?.Shutdown(0);
        }
        catch
        {
            Environment.Exit(0);
        }
    }

    private enum Page { Home, Execute, Settings, MazeSettings }
    private enum MazeSettingsSection { Basic, Treasure, Shop, CircleShop }
    private enum SettingsSection { General, Hotkey, Roster, Redeem }

    private void SetPage(Page page)
    {
        HomePanel.Visibility = page == Page.Home ? Visibility.Visible : Visibility.Collapsed;
        ExecutionPanel.Visibility = page == Page.Execute ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        MazeSettingsPanel.Visibility = page == Page.MazeSettings ? Visibility.Visible : Visibility.Collapsed;
        MazeSettingsBackButton.Visibility = page == Page.MazeSettings ? Visibility.Visible : Visibility.Collapsed;
        if (page != Page.Execute && _isLogDrawerOpen)
            CollapseLogDrawer();
        else
            LogDrawer.Visibility = page == Page.Execute && _isLogDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
        HomeNavButton.Background = page == Page.Home ? new SolidColorBrush(Color.FromRgb(43, 50, 61)) : Brushes.Transparent;
        ExecuteNavButton.Background = page is Page.Execute or Page.MazeSettings ? new SolidColorBrush(Color.FromRgb(43, 50, 61)) : Brushes.Transparent;
        SettingsNavButton.Background = page == Page.Settings ? new SolidColorBrush(Color.FromRgb(43, 50, 61)) : Brushes.Transparent;
    }

    private void ShowHomeButton_Click(object sender, RoutedEventArgs e) => SetPage(Page.Home);
    private void ShowExecuteButton_Click(object sender, RoutedEventArgs e) => SetPage(Page.Execute);
    private void ShowSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        LoadSettings();
        SetPage(Page.Settings);
        ShowSettingsSection(SettingsSection.General);
    }

    private void ShowSettingsGeneralButton_Click(object sender, RoutedEventArgs e) => ShowSettingsSection(SettingsSection.General);
    private void ShowSettingsHotkeyButton_Click(object sender, RoutedEventArgs e) => ShowSettingsSection(SettingsSection.Hotkey);
    private void ShowSettingsRedeemButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRedemptionUi();
        ShowSettingsSection(SettingsSection.Redeem);
        _ = SyncRedemptionCodesAsync(quiet: true, promptIfNew: false);
    }

    private void ShowSettingsSection(SettingsSection section)
    {
        SettingsGeneralSection.Visibility = section == SettingsSection.General ? Visibility.Visible : Visibility.Collapsed;
        SettingsHotkeySection.Visibility = section == SettingsSection.Hotkey ? Visibility.Visible : Visibility.Collapsed;
        SettingsRosterSection.Visibility = section == SettingsSection.Roster ? Visibility.Visible : Visibility.Collapsed;
        SettingsRedeemSection.Visibility = section == SettingsSection.Redeem ? Visibility.Visible : Visibility.Collapsed;
        var active = new SolidColorBrush(Color.FromRgb(59, 66, 78));
        SettingsGeneralNavButton.Background = section == SettingsSection.General ? active : Brushes.Transparent;
        SettingsHotkeyNavButton.Background = section == SettingsSection.Hotkey ? active : Brushes.Transparent;
        SettingsRosterNavButton.Background = section == SettingsSection.Roster ? active : Brushes.Transparent;
        SettingsRedeemNavButton.Background = section == SettingsSection.Redeem ? active : Brushes.Transparent;
    }

    private async void CaptureStartButton_Click(object sender, RoutedEventArgs e)
    {
        // 首页「启动」：空闲时开一条龙；任一任务运行中则停止。
        if (IsAnyTaskBusy())
        {
            StopButton_Click(sender, e);
            return;
        }

        await StartPipelineFromUiAsync();
    }

    private bool IsAnyTaskBusy() =>
        _runCancellation is not null || _isPaused ||
        (_captureBootstrapCts is { IsCancellationRequested: false });

    /// <summary>分身观看窗经 Named Pipe 遥控本实例启动/停止任务。</summary>
    internal string HandleChildSessionTaskCommand(string command)
    {
        if (string.Equals(command, ChildSessionTaskBridge.CmdStatus, StringComparison.OrdinalIgnoreCase))
            return IsAnyTaskBusy() ? ChildSessionTaskBridge.ReplyBusy : ChildSessionTaskBridge.ReplyIdle;

        if (string.Equals(command, ChildSessionTaskBridge.CmdStop, StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.Invoke(() => StopButton_Click(this, new RoutedEventArgs()));
            return ChildSessionTaskBridge.ReplyOk;
        }

        if (string.Equals(command, ChildSessionTaskBridge.CmdStart, StringComparison.OrdinalIgnoreCase))
        {
            if (IsAnyTaskBusy())
                return ChildSessionTaskBridge.ReplyBusy;

            Dispatcher.InvokeAsync(async () =>
            {
                try { await StartPipelineFromUiAsync(); }
                catch (Exception ex) { AppendLog("远程启动任务失败：" + ex.GetBaseException().Message); }
            });
            return ChildSessionTaskBridge.ReplyOk;
        }

        return "ERR unknown command";
    }

    private async Task StartPipelineFromUiAsync()
    {
        SetPage(Page.Execute);
        OpenLogDrawer();
        PersistPipelineSelectionFromUi();
        AutomationConfig pipelineCfg = ConfigStore.Load();
        if (pipelineCfg.MazeTaskEnabled && !PromptSettlementShopIfNeeded())
            return;
        if (!await EnsureCaptureForRunAsync("pipeline"))
            return;
        await StartPipelineAsync();
    }

    private void UpdateCaptureUi()
    {
        bool taskBusy = IsAnyTaskBusy();
        bool running = _captureSession.IsRunning;
        CaptureStartButton.Content = taskBusy ? "■  停止" : "▷  启动";
        CaptureStartButton.ToolTip = taskBusy
            ? "停止当前任务（一条龙或单项任务）"
            : "按任务页开关与顺序启动一条龙";
        CaptureStartButton.Background = new SolidColorBrush(Color.FromRgb(59, 66, 78));
        MazeStatusText.Text = taskBusy
            ? (_activeTask == ActiveTask.Pipeline ? "一条龙运行中。" : "任务运行中。")
            : running ? "截图器已就绪。" : "等待截图器启动。";
    }

    private void LaunchGameCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        AutomationConfig config = ConfigStore.Load();
        config.LaunchGameWithCapture = LaunchGameCheckBox.IsChecked == true;
        ConfigStore.Save(config);
    }

    private void RunWindowComboBox_DropDownOpened(object sender, EventArgs e) => LoadRunWindows();

    private void LoadRunWindows()
    {
        AutomationConfig config = ConfigStore.Load();
        var capture = new WindowCaptureService();
        List<WindowCandidate> candidates = capture.EnumerateWindows();
        _loadingRunWindows = true;
        try
        {
            RunWindowComboBox.Items.Clear();
            RunWindowComboBox.Items.Add(new ComboBoxItem { Content = "游戏窗口（默认）", Tag = null });
            foreach (WindowCandidate candidate in candidates)
                RunWindowComboBox.Items.Add(new ComboBoxItem { Content = candidate.DisplayName, Tag = candidate });

            int selectedIndex = 0;
            if (config.WindowSelectionMode.Equals("selected", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 1; i < RunWindowComboBox.Items.Count; i++)
                {
                    if (RunWindowComboBox.Items[i] is ComboBoxItem { Tag: WindowCandidate candidate } &&
                        candidate.ProcessName.Equals(config.SelectedWindowProcessName, StringComparison.OrdinalIgnoreCase) &&
                        candidate.ClassName.Equals(config.SelectedWindowClassName, StringComparison.Ordinal) &&
                        candidate.Title.Equals(config.SelectedWindowTitle, StringComparison.Ordinal))
                    {
                        selectedIndex = i;
                        break;
                    }
                }
                if (selectedIndex == 0)
                {
                    RunWindowComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = $"已保存（当前未找到）— {config.SelectedWindowProcessName} — {config.SelectedWindowTitle}",
                        Tag = "saved"
                    });
                    selectedIndex = RunWindowComboBox.Items.Count - 1;
                }
            }
            RunWindowComboBox.SelectedIndex = selectedIndex;
        }
        finally { _loadingRunWindows = false; }
    }

    private void RunWindowComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingRunWindows || !IsLoaded || RunWindowComboBox.SelectedItem is not ComboBoxItem item)
            return;
        if (item.Tag is string) return;
        AutomationConfig config = ConfigStore.Load();
        if (item.Tag is WindowCandidate candidate)
        {
            config.WindowSelectionMode = "selected";
            config.SelectedWindowProcessName = candidate.ProcessName;
            config.SelectedWindowClassName = candidate.ClassName;
            config.SelectedWindowTitle = candidate.Title;
            AppendLog("已保存运行窗口：" + candidate.DisplayName);
        }
        else
        {
            config.WindowSelectionMode = "game";
            config.SelectedWindowProcessName = "";
            config.SelectedWindowClassName = "";
            config.SelectedWindowTitle = "";
            AppendLog("运行窗口已恢复为默认游戏窗口。");
        }
        ConfigStore.Save(config);
    }

    private void GameSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SetPage(Page.Settings);
        ShowSettingsSection(SettingsSection.General);
        GameSettingsCard.BringIntoView();
    }

    private void MazeSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        LoadSettings();
        SetPage(Page.MazeSettings);
        ShowMazeSettingsSection(MazeSettingsSection.Basic);
    }

    private void ShowMazeBasicSettingsButton_Click(object sender, RoutedEventArgs e) => ShowMazeSettingsSection(MazeSettingsSection.Basic);
    private void ShowMazeTreasureSettingsButton_Click(object sender, RoutedEventArgs e) => ShowMazeSettingsSection(MazeSettingsSection.Treasure);
    private void ShowMazeShopSettingsButton_Click(object sender, RoutedEventArgs e) => ShowMazeSettingsSection(MazeSettingsSection.Shop);
    private void ShowCircleShopSettingsButton_Click(object sender, RoutedEventArgs e) => ShowMazeSettingsSection(MazeSettingsSection.CircleShop);

    private void ShowMazeSettingsSection(MazeSettingsSection section)
    {
        MazeBasicSettingsSection.Visibility = section == MazeSettingsSection.Basic ? Visibility.Visible : Visibility.Collapsed;
        MazeTreasureSettingsSection.Visibility = section == MazeSettingsSection.Treasure ? Visibility.Visible : Visibility.Collapsed;
        MazeShopSettingsSection.Visibility = section == MazeSettingsSection.Shop ? Visibility.Visible : Visibility.Collapsed;
        CircleShopSettingsSection.Visibility = section == MazeSettingsSection.CircleShop ? Visibility.Visible : Visibility.Collapsed;
        var active = new SolidColorBrush(Color.FromRgb(59, 66, 78));
        MazeBasicNavButton.Background = section == MazeSettingsSection.Basic ? active : Brushes.Transparent;
        MazeTreasureNavButton.Background = section == MazeSettingsSection.Treasure ? active : Brushes.Transparent;
        MazeShopNavButton.Background = section == MazeSettingsSection.Shop ? active : Brushes.Transparent;
        CircleShopNavButton.Background = section == MazeSettingsSection.CircleShop ? active : Brushes.Transparent;
    }

    private void ReturnToExecutionButton_Click(object sender, RoutedEventArgs e) => SetPage(Page.Execute);

    private void ShowLogDrawerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLogDrawerOpen)
            CollapseLogDrawer();
        else
            OpenLogDrawer();
    }

    private void CloseLogDrawerButton_Click(object sender, RoutedEventArgs e)
    {
        CollapseLogDrawer();
    }

    private async void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ExportLogButton.IsEnabled)
            return;

        ExportLogButton.IsEnabled = false;
        string previousContent = ExportLogButton.Content as string ?? "导出日志";
        ExportLogButton.Content = "导出中…";
        try
        {
            Directory.CreateDirectory(ConfigStore.ExportsDirectory);
            string destination = Path.Combine(
                ConfigStore.ExportsDirectory,
                $"Better-Muv-log-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            string directory = _diagnosticSession.RunDirectoryPath
                ?? _diagnosticSession.DirectoryPath
                ?? "";
            string log = LogBox.Text ?? "";
            var screenshot = WindowCaptureService.LatestScreenshot;
            int count = await Task.Run(() => LogBundleExporter.Export(destination, log, directory, screenshot));
            AppendLog($"已导出日志和截图（{count} 张）：{destination}");
            OpenExportLocation(destination);
        }
        catch (Exception exception)
        {
            AppendLog("导出日志失败：" + exception.Message);
        }
        finally
        {
            ExportLogButton.Content = previousContent;
            ExportLogButton.IsEnabled = true;
        }
    }

    private static void OpenExportLocation(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
                return;
            }

            string? folder = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            /* 打开资源管理器失败不影响导出本身 */
        }
    }

    private void OpenLogDrawer()
    {
        if (!_isLogDrawerOpen)
        {
            _widthBeforeLogDrawer = Width;
            if (WindowState == WindowState.Normal)
                Width += LogDrawerWidth;
        }
        _isLogDrawerOpen = true;
        LogDrawerColumn.Width = new GridLength(LogDrawerWidth);
        LogDrawer.Visibility = Visibility.Visible;
    }

    private void CollapseLogDrawer()
    {
        _isLogDrawerOpen = false;
        LogDrawer.Visibility = Visibility.Collapsed;
        LogDrawerColumn.Width = new GridLength(0);
        if (_widthBeforeLogDrawer is double width && WindowState == WindowState.Normal)
            Width = Math.Max(MinWidth, width);
        _widthBeforeLogDrawer = null;
    }

    private void BrowseGameButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择游戏 exe 或快捷方式（.lnk）",
            Filter =
                "可执行文件或快捷方式|*.exe;*.lnk|" +
                "可执行文件 (*.exe)|*.exe|" +
                "快捷方式 (*.lnk)|*.lnk|" +
                "所有文件|*.*",
            FilterIndex = 1,
            CheckFileExists = true,
            // 不自动解引用，避免快捷方式目标被静默换成 schtasks 等非游戏路径。
            DereferenceLinks = false
        };
        if (!string.IsNullOrWhiteSpace(GamePathBox.Text))
        {
            try
            {
                string? dir = Path.GetDirectoryName(GamePathBox.Text.Trim().Trim('"'));
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    dialog.InitialDirectory = dir;
            }
            catch
            {
                // 忽略非法路径
            }
        }

        if (dialog.ShowDialog(this) != true) return;
        string selected = dialog.FileName;
        string? normalized = GamePathLocator.TryNormalize(selected, out string reason);
        if (normalized is null)
        {
            AppendLog("未保存游戏路径：" + reason);
            AppendLog("你选择的是：" + selected);
            MessageBox.Show(this, reason + "\n\n已选：" + selected, "游戏路径无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ApplyGamePath(normalized, quiet: false);
    }

    private void FindGameButton_Click(object sender, RoutedEventArgs e)
    {
        string? found = GamePathLocator.TryFind(GamePathBox.Text);
        if (found is null)
        {
            const string msg = "未找到游戏：请确认已安装，或手动浏览选择要启动的 .exe / 指向它的快捷方式。";
            AppendLog(msg);
            MessageBox.Show(this, msg, "未找到游戏", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ApplyGamePath(found, quiet: false);
    }

    private void GamePathBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsLoaded) return;
        string path = GamePathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
            return;
        if (GamePathLocator.IsValid(path))
        {
            ApplyGamePath(path, quiet: true);
            return;
        }

        string? normalized = GamePathLocator.TryNormalize(path, out string reason);
        if (normalized is null)
        {
            AppendLog("未保存游戏路径：" + reason);
            return;
        }

        ApplyGamePath(normalized, quiet: false);
    }

    private void ApplyGamePath(string path, bool quiet)
    {
        string? normalized = GamePathLocator.TryNormalize(path, out string reason);
        if (normalized is null)
        {
            if (!quiet)
            {
                AppendLog("未保存游戏路径：" + reason);
                MessageBox.Show(this, reason, "游戏路径", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        GamePathBox.Text = normalized;
        AutomationConfig config = ConfigStore.Load();
        config.GameExecutablePath = normalized;

        // DMM FastLauncher 快捷方式：保留 .lnk，并把计划任务参数记下来备查。
        if (GamePathLocator.IsShortcut(normalized))
        {
            (string? target, string? workDir) = GamePathLocator.TryResolveShortcutDetails(normalized);
            string? lnkArgs = GamePathLocator.TryResolveShortcutArguments(normalized);
            if (GamePathLocator.IsSchtasksLauncher(target) &&
                GamePathLocator.HasSchtasksRunArguments(lnkArgs))
            {
                config.GameLaunchArguments = lnkArgs!;
                if (!quiet)
                    AppendLog(
                        $"已保存 DMM 快速启动快捷方式：{normalized}\n" +
                        $"启动方式：schtasks {lnkArgs}" +
                        (string.IsNullOrWhiteSpace(workDir) ? "" : $"\n工作目录：{workDir}"));
            }
            else if (!quiet)
            {
                AppendLog($"已保存快捷方式（启动时按系统双击方式打开）：{normalized}");
            }
        }

        ConfigStore.Save(config);
        if (!quiet)
            AppendLog($"已永久保存游戏路径：{normalized}\n配置文件：{ConfigStore.UserConfigPath}");
    }

    private void EnsureGamePathResolved()
    {
        AutomationConfig config = ConfigStore.Load();
        if (GamePathLocator.IsValid(config.GameExecutablePath, config.GameLaunchArguments))
        {
            GamePathBox.Text = config.GameExecutablePath;
            return;
        }

        // 裸 schtasks 或缺文件时：优先找回桌面 DMM 快捷方式（支持这种启动方式）。
        string? found = GamePathLocator.TryRecoverLaunchPath(
            config.GameExecutablePath, config.GameLaunchArguments);
        if (found is null)
        {
            GamePathBox.Text = config.GameExecutablePath;
            if (GamePathLocator.IsSchtasksLauncher(config.GameExecutablePath) &&
                !GamePathLocator.HasSchtasksRunArguments(config.GameLaunchArguments))
            {
                AppendLog(
                    "当前是 schtasks.exe 但缺少 /run /tn 参数。" +
                    "DMM 快速启动请浏览选择桌面上的 .lnk（会按快捷方式原样启动）。");
            }
            return;
        }

        ApplyGamePath(found, quiet: true);
        AppendLog("已自动恢复游戏启动路径：" + found);
    }

    private void SaveGameLaunchSettings()
    {
        string path = GamePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
            return;
        ApplyGamePath(path, quiet: true);
    }

    private async Task<bool> EnsureCaptureForRunAsync(string statusTarget)
    {
        AutomationConfig config = ConfigStore.Load();
        // 千机链无人值守：若已配置游戏路径，本次会话允许自动拉起游戏（不改写磁盘配置）。
        if (AppInstance.AutoStartPipeline && !string.IsNullOrWhiteSpace(config.GameExecutablePath))
            config.LaunchGameWithCapture = true;

        if (_captureSession.IsRunning && !_captureSession.HasLiveWindow(config))
        {
            AppendLog(config.LaunchGameWithCapture
                ? "游戏窗口已消失，将重新启动游戏并截图器。"
                : "游戏窗口已消失，请先打开游戏；正在重试连接截图器。");
            _captureSession.Stop();
        }

        if (_captureSession.IsRunning)
            return true;
        if (statusTarget == "maze")
            MazeStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "mainQuest")
            MainQuestStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "hardMainQuest")
            HardMainQuestStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyShop")
            DailyShopStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyFreeGift")
            DailyFreeGiftStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyExercises")
            DailyExercisesStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailySimulationTower")
            DailySimulationTowerStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyActivity")
            DailyActivityStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "activityMissions")
            ActivityMissionsStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyMgArena")
            DailyMgArenaStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyMissions")
            DailyMissionsStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyCircle")
            DailyCircleStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyHarvest")
            DailyHarvestStatusText.Text = "正在启动截图器…";
        else if (statusTarget == "dailyFreeBoost")
            DailyFreeBoostStatusText.Text = "正在启动截图器…";
        try
        {
            _captureBootstrapCts?.Cancel();
            _captureBootstrapCts?.Dispose();
            _captureBootstrapCts = new CancellationTokenSource();
            UpdateRunUi();
            AppendLog("正在启动截图器 / 等待游戏就绪（可点停止打断）…");
            try
            {
                await _captureSession.StartAsync(config, _captureBootstrapCts.Token);
            }
            finally
            {
                _captureBootstrapCts?.Dispose();
                _captureBootstrapCts = null;
                UpdateRunUi();
            }

            UpdateCaptureUi();
            AppendLog("执行任务前已自动启动截图器。");
            return true;
        }
        catch (OperationCanceledException)
        {
            AppendLog("截图器启动已取消。");
            UpdateCaptureUi();
            UpdateRunUi();
            return false;
        }
        catch (Exception exception)
        {
            string message = "截图器启动失败：" + exception.Message;
            if (statusTarget == "maze")
                MazeStatusText.Text = message;
            else if (statusTarget == "mainQuest")
                MainQuestStatusText.Text = message;
            else if (statusTarget == "hardMainQuest")
                HardMainQuestStatusText.Text = message;
            else if (statusTarget == "dailyShop")
                DailyShopStatusText.Text = message;
            else if (statusTarget == "dailyFreeGift")
                DailyFreeGiftStatusText.Text = message;
            else if (statusTarget == "dailyExercises")
                DailyExercisesStatusText.Text = message;
            else if (statusTarget == "dailySimulationTower")
                DailySimulationTowerStatusText.Text = message;
            else if (statusTarget == "dailyActivity")
                DailyActivityStatusText.Text = message;
            else if (statusTarget == "activityMissions")
                ActivityMissionsStatusText.Text = message;
            else if (statusTarget == "dailyMgArena")
                DailyMgArenaStatusText.Text = message;
            else if (statusTarget == "dailyMissions")
                DailyMissionsStatusText.Text = message;
            else if (statusTarget == "dailyCircle")
                DailyCircleStatusText.Text = message;
            else if (statusTarget == "dailyHarvest")
                DailyHarvestStatusText.Text = message;
            else if (statusTarget == "dailyFreeBoost")
                DailyFreeBoostStatusText.Text = message;
            AppendLog("无法执行任务：" + message);
            UpdateRunUi();
            return false;
        }
    }

    private async void RunMazeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.Maze && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!PromptSettlementShopIfNeeded())
            return;
        if (!await EnsureCaptureForRunAsync("maze"))
            return;
        await StartMazeAsync();
    }

    private async void RunMainQuestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.MainQuest && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("mainQuest"))
            return;
        await StartMainQuestAsync();
    }

    private async void RunHardMainQuestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.HardMainQuest && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("hardMainQuest"))
            return;
        await StartHardMainQuestAsync();
    }

    private async void RunDailyShopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyShop && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyShop"))
            return;
        await StartDailyShopAsync();
    }

    private async void RunDailyFreeGiftButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyFreeGift && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyFreeGift"))
            return;
        await StartDailyFreeGiftAsync();
    }

    private async void RunDailyExercisesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyExercises && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyExercises"))
            return;
        await StartDailyExercisesAsync();
    }

    private async void RunDailySimulationTowerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailySimulationTower && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailySimulationTower"))
            return;
        await StartDailySimulationTowerAsync();
    }

    private async void RunDailyActivityButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyActivity && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyActivity"))
            return;
        await StartDailyActivityAsync();
    }

    private async void RunActivityMissionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.ActivityMissions && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }

        if (_activeTask != ActiveTask.None)
            return;

        if (!await EnsureCaptureForRunAsync("activityMissions"))
            return;
        await StartActivityMissionsAsync();
    }

    private async void RunDailyMgArenaButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyMgArena && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }

        if (_runCancellation is not null || _isPaused)
            return;
        if (!await EnsureCaptureForRunAsync("dailyMgArena"))
            return;
        await StartDailyMgArenaAsync();
    }

    private async void RunDailyMissionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyMissions && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyMissions"))
            return;
        await StartDailyMissionsAsync();
    }

    private async void RunDailyCircleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyCircle && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyCircle"))
            return;
        await StartDailyCircleAsync();
    }

    private async void RunDailyHarvestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyHarvest && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
        {
            AppendLog("每日收菜：当前有其它任务在运行或已暂停，请先停止后再试。");
            return;
        }
        OpenLogDrawer();
        AppendLog("每日收菜：开始执行。");
        DailyHarvestStatusText.Text = "正在启动…";
        DailyHarvestStatusText.Visibility = Visibility.Visible;
        if (!await EnsureCaptureForRunAsync("dailyHarvest"))
            return;
        await StartDailyHarvestAsync();
    }

    private async void RunDailyFreeBoostButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.DailyFreeBoost && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        if (!await EnsureCaptureForRunAsync("dailyFreeBoost"))
            return;
        await StartDailyFreeBoostAsync();
    }


    private async void RunPipelineButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.Pipeline && (_runCancellation is not null || _isPaused))
        {
            PauseResumeButton_Click(sender, e);
            return;
        }
        if (_runCancellation is not null || _isPaused)
            return;
        OpenLogDrawer();
        // 一条龙含迷宫时同样提示未配置商店。
        PersistPipelineSelectionFromUi();
        AutomationConfig pipelineCfg = ConfigStore.Load();
        if (pipelineCfg.MazeTaskEnabled && !PromptSettlementShopIfNeeded())
            return;
        if (!await EnsureCaptureForRunAsync("pipeline"))
            return;
        await StartPipelineAsync();
    }

    /// <summary>
    /// 初次跑迷宫且结算商店无任何购买配置时弹窗；选「是」打开商店设置并中止本次启动。
    /// </summary>
    private bool PromptSettlementShopIfNeeded()
    {
        AutomationConfig config = ConfigStore.Load();
        if (config.SettlementShopHintAccepted || config.SettlementPurchases.HasAnyPurchase())
            return true;

        // 无人值守（千机链 -o）不弹窗，默认跳过结算商店配置提示。
        if (AppInstance.IsCliScheduled)
        {
            config.SettlementShopHintAccepted = true;
            ConfigStore.Save(config);
            AppendLog("命令行调度：已跳过结算商店配置提示。");
            return true;
        }

        MessageBoxResult choice = MessageBox.Show(
            this,
            "当前结算商店尚未配置购买项。\n迷宫结算时将跳过购买，直接点「完了」。\n\n是否现在去配置？",
            "结算商店提示",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (choice == MessageBoxResult.Yes)
        {
            LoadSettings();
            SetPage(Page.MazeSettings);
            ShowMazeSettingsSection(MazeSettingsSection.Shop);
            AppendLog("已打开结算商店设置；配置购买数量后再启动迷宫。");
            return false;
        }

        config.SettlementShopHintAccepted = true;
        ConfigStore.Save(config);
        AppendLog("已跳过商店配置提示；之后可在迷宫设置 → 结算商店中配置购买。");
        return true;
    }

    private async Task StartMazeAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        PersistMazeSettings(quiet: true);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.Maze;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunMazeCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "迷宫已暂停。" : "迷宫已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("迷宫错误：" + exception.Message);
            CaptureOnAutoStop("maze");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartMainQuestAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.MainQuest;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunMainQuestCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "自动主线已暂停。" : "自动主线已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("自动主线错误：" + exception.Message);
            CaptureOnAutoStop("mainQuest");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartHardMainQuestAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.HardMainQuest;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunHardMainQuestCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "困难主线已暂停。" : "困难主线已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("困难主线错误：" + exception.Message);
            CaptureOnAutoStop("hardMainQuest");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyShopAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyShop;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyShopCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日商店已暂停。" : "每日商店已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日商店错误：" + exception.Message);
            CaptureOnAutoStop("dailyShop");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyFreeGiftAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyFreeGift;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyFreeGiftCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日免费礼包已暂停。" : "每日免费礼包已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日免费礼包错误：" + exception.Message);
            CaptureOnAutoStop("dailyFreeGift");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyExercisesAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyExercises;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyExercisesCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日演习已暂停。" : "每日演习已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日演习错误：" + exception.Message);
            CaptureOnAutoStop("dailyExercises");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailySimulationTowerAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailySimulationTower;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailySimulationTowerCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            if (_pauseRequested)
            {
                AppendLog("每日模拟战斗爬塔已暂停。");
            }
            else if (_userStopRequested)
            {
                AppendLog("每日模拟战斗爬塔已停止。");
                CaptureOnAutoStop("dailySimulationTower-stop");
            }
            else
            {
                AppendLog("每日模拟战斗爬塔已停止，标记失败并执行退出回主页。");
                CaptureOnAutoStop("dailySimulationTower-stop");
                try
                {
                    await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                        .RecoverToHomeAsync("每日模拟战斗爬塔", CancellationToken.None);
                }
                catch
                {
                    // 退出恢复失败不掩盖停止本身。
                }
            }
        }
        catch (Exception exception)
        {
            AppendLog("每日模拟战斗爬塔错误：" + exception.Message);
            CaptureOnAutoStop("dailySimulationTower");
            try
            {
                await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                    .RecoverToHomeAsync("每日模拟战斗爬塔", CancellationToken.None);
            }
            catch
            {
                // 忽略
            }
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyActivityAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyActivity;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyActivityCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日课外活动已暂停。" : "每日课外活动已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日课外活动错误：" + exception.Message);
            CaptureOnAutoStop("dailyActivity");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartActivityMissionsAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.ActivityMissions;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunActivityMissionsCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "活动任务领取已暂停。" : "活动任务领取已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("活动任务领取错误：" + exception.Message);
            CaptureOnAutoStop("activityMissions");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyMgArenaAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyMgArena;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyMgArenaCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "公式MG竞技已暂停。" : "公式MG竞技已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("公式MG竞技错误：" + exception.Message);
            CaptureOnAutoStop("dailyMgArena");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyMissionsAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyMissions;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyMissionsCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日任务已暂停。" : "每日任务已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日任务错误：" + exception.Message);
            CaptureOnAutoStop("dailyMissions");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyCircleAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyCircle;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyCircleCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日社团已暂停。" : "每日社团已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日社团错误：" + exception.Message);
            CaptureOnAutoStop("dailyCircle");
        }
        finally
        {
            FinishRunSession();
        }
    }


    private async Task StartDailyHarvestAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyHarvest;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyHarvestCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日收菜已暂停。" : "每日收菜已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日收菜错误：" + exception.Message);
            CaptureOnAutoStop("dailyHarvest");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartDailyFreeBoostAsync()
    {
        if (_runCancellation is not null) return;
        bool resume = _isPaused;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        _activeTask = ActiveTask.DailyFreeBoost;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            await RunDailyFreeBoostCoreAsync(_runCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "每日免费加速已暂停。" : "每日免费加速已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("每日免费加速错误：" + exception.Message);
            CaptureOnAutoStop("dailyFreeBoost");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private async Task StartPipelineAsync()
    {
        if (_runCancellation is not null) return;
        PersistMazeSettings(quiet: true);
        bool resume = _isPaused && _activeTask == ActiveTask.Pipeline;
        BeginRunLogSession(resume);
        _resumeDiagnosticTask = resume;
        BeginDiagnosticRun(resume);
        _isPaused = false;
        _pauseRequested = false;
        _userStopRequested = false;
        if (!resume)
        {
            // 以当前任务列表 UI（顺序 + 开关）为准并写回配置，避免“看起来开了但没跑”。
            PersistPipelineSelectionFromUi();
            AutomationConfig config = ConfigStore.Load();
            _pipelineQueue.Clear();
            foreach (string id in AutomationConfig.NormalizePipelineTaskOrder(config.PipelineTaskOrder))
            {
                if (id == "maze" && config.MazeTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "mainQuest" && config.MainQuestTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "hardMainQuest" && config.HardMainQuestTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyShop" && config.DailyShopTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyFreeGift" && config.DailyFreeGiftTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyExercises" && config.DailyExercisesTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailySimulationTower" && config.DailySimulationTowerTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyActivity" && config.DailyActivityTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "activityMissions" && config.ActivityMissionsTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyMgArena" && config.DailyMgArenaTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyMissions" && config.DailyMissionsTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyCircle" && config.DailyCircleTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyHarvest" && config.DailyHarvestTaskEnabled)
                    _pipelineQueue.Add(id);
                else if (id == "dailyFreeBoost" && config.DailyFreeBoostTaskEnabled)
                    _pipelineQueue.Add(id);
            }

            _pipelineIndex = 0;
            if (_pipelineQueue.Count == 0)
            {
                AppendLog("一条龙未启用任何任务，已取消。请打开右侧开关后再运行。");
                _activeTask = ActiveTask.None;
                UpdateRunUi();
                return;
            }

            ClearPipelineResultHints();
            AppendLog("一条龙队列：" + string.Join(" → ", _pipelineQueue.Select(PipelineTaskDisplayName)) +
                      $"（共 {_pipelineQueue.Count} 项）。");
            if (_pipelineQueue.Contains("maze") && config.MazeRunLimit == 0)
                AppendLog("提示：迷宫次数为「无限」，后续任务会等迷宫手动停止后才会开始。");
        }

        _activeTask = ActiveTask.Pipeline;
        _runCancellation = new CancellationTokenSource();
        UpdateRunUi();
        try
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(250, _runCancellation.Token);
            while (_pipelineIndex < _pipelineQueue.Count)
            {
                string id = _pipelineQueue[_pipelineIndex];
                SetPipelineResultHint(id, PipelineHintState.Running);
                AppendLog($"一条龙：开始 {PipelineTaskDisplayName(id)}（{_pipelineIndex + 1}/{_pipelineQueue.Count}）。");
                try
                {
                    TaskRunResult result = await RunPipelineTaskOnceAsync(id, _runCancellation.Token);
                    if (!result.Ok)
                    {
                        AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 首次未成功 — {result.Detail ?? "失败"}，进入失败处理并重试一次。");
                        CaptureOnAutoStop(id + "-fail1");
                        bool homeOk = await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                            .RecoverToHomeAsync(PipelineTaskDisplayName(id), _runCancellation.Token);
                        if (!homeOk)
                        {
                            SetPipelineResultHint(id, PipelineHintState.Failure, result.Detail);
                            AppendLog("一条龙：失败处理后无法回到主界面，停止一条龙。");
                            CaptureOnAutoStop("pipeline-no-home");
                            break;
                        }

                        result = await RunPipelineTaskOnceAsync(id, _runCancellation.Token);
                        if (!result.Ok)
                        {
                            AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 重试仍失败 — {result.Detail ?? "失败"}");
                            SetPipelineResultHint(id, PipelineHintState.Failure, result.Detail);
                            CaptureOnAutoStop(id);
                            homeOk = await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                                .RecoverToHomeAsync(PipelineTaskDisplayName(id), _runCancellation.Token);
                            if (!homeOk)
                            {
                                AppendLog("一条龙：最终失败后无法回到主界面，停止一条龙。");
                                CaptureOnAutoStop("pipeline-no-home");
                                break;
                            }

                            AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 已回主页，跳过并继续下一项。");
                        }
                        else
                        {
                            AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 失败处理后重试成功。");
                            SetPipelineResultHint(id, PipelineHintState.Success, result.Detail);
                        }
                    }
                    else
                        SetPipelineResultHint(id, PipelineHintState.Success, result.Detail);
                }
                catch (OperationCanceledException)
                {
                    if (_pauseRequested)
                    {
                        SetPipelineResultHint(id, PipelineHintState.Running, "已暂停，可继续");
                        TextBlock? tip = PipelineResultTipFor(id);
                        if (tip is not null)
                            tip.Text = "已暂停";
                        throw;
                    }

                    // 用户停止：立刻结束整条队列，不再逐项恢复/继续。
                    SetPipelineResultHint(id, PipelineHintState.Failure, "用户停止");
                    int remaining = Math.Max(0, _pipelineQueue.Count - _pipelineIndex - 1);
                    for (int i = _pipelineIndex + 1; i < _pipelineQueue.Count; i++)
                        SetPipelineResultHint(_pipelineQueue[i], PipelineHintState.Cancelled, "未执行");
                    AppendLog(remaining > 0
                        ? $"一条龙：已停止「{PipelineTaskDisplayName(id)}」，跳过后续 {remaining} 项。"
                        : $"一条龙：已停止「{PipelineTaskDisplayName(id)}」。");
                    CaptureOnAutoStop(id + "-stop");
                    if (!_userStopRequested)
                    {
                        // 非用户停止的取消（极少）：仍尝试退回主页。
                        try
                        {
                            await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                                .RecoverToHomeAsync(PipelineTaskDisplayName(id), CancellationToken.None);
                        }
                        catch
                        {
                            // 退出恢复失败不掩盖停止本身。
                        }
                    }

                    throw;
                }
                catch (Exception taskEx)
                {
                    AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 出错 — {taskEx.Message}，进入失败处理并重试一次。");
                    CaptureOnAutoStop(id + "-ex1");
                    try
                    {
                        bool homeOk = await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                            .RecoverToHomeAsync(PipelineTaskDisplayName(id), _runCancellation.Token);
                        if (!homeOk)
                        {
                            SetPipelineResultHint(id, PipelineHintState.Failure, taskEx.Message);
                            AppendLog("一条龙：异常后无法回到主界面，停止一条龙。");
                            CaptureOnAutoStop("pipeline-no-home");
                            break;
                        }

                        TaskRunResult retry = await RunPipelineTaskOnceAsync(id, _runCancellation.Token);
                        if (retry.Ok)
                        {
                            AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 异常后重试成功。");
                            SetPipelineResultHint(id, PipelineHintState.Success, retry.Detail);
                        }
                        else
                        {
                            SetPipelineResultHint(id, PipelineHintState.Failure, retry.Detail ?? taskEx.Message);
                            AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 重试仍失败 — {retry.Detail ?? taskEx.Message}");
                            CaptureOnAutoStop(id);
                            homeOk = await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                                .RecoverToHomeAsync(PipelineTaskDisplayName(id), _runCancellation.Token);
                            if (!homeOk)
                            {
                                AppendLog("一条龙：最终失败后无法回到主界面，停止一条龙。");
                                CaptureOnAutoStop("pipeline-no-home");
                                break;
                            }

                            AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 已回主页，跳过并继续下一项。");
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception retryEx)
                    {
                        SetPipelineResultHint(id, PipelineHintState.Failure, retryEx.Message);
                        AppendLog($"一条龙：{PipelineTaskDisplayName(id)} 重试出错 — {retryEx.Message}");
                        CaptureOnAutoStop(id);
                        bool homeOk = false;
                        try
                        {
                            homeOk = await new TaskFailureHandler(ConfigStore.Load(), AppendLog)
                                .RecoverToHomeAsync(PipelineTaskDisplayName(id), CancellationToken.None);
                        }
                        catch { /* ignore */ }

                        if (!homeOk)
                        {
                            AppendLog("一条龙：最终失败后无法回到主界面，停止一条龙。");
                            CaptureOnAutoStop("pipeline-no-home");
                            break;
                        }
                    }
                }

                _pipelineIndex++;
            }

            AppendLog("一条龙：已按顺序跑完启用的任务。");
        }
        catch (OperationCanceledException)
        {
            AppendLog(_pauseRequested ? "一条龙已暂停。" : "一条龙已停止。");
        }
        catch (Exception exception)
        {
            AppendLog("一条龙错误：" + exception.Message);
            CaptureOnAutoStop("pipeline");
        }
        finally
        {
            FinishRunSession();
        }
    }

    private enum PipelineHintState { Running, Success, Failure, Cancelled }

    private void ClearPipelineResultHints()
    {
        foreach (TextBlock tip in PipelineResultTips())
        {
            tip.Text = "";
            tip.Visibility = Visibility.Collapsed;
            tip.ToolTip = null;
        }
    }

    private IEnumerable<TextBlock> PipelineResultTips()
    {
        yield return MazePipelineResultText;
        yield return MainQuestPipelineResultText;
        yield return HardMainQuestPipelineResultText;
        yield return DailyShopPipelineResultText;
        yield return DailyFreeGiftPipelineResultText;
        yield return DailyExercisesPipelineResultText;
        yield return DailySimulationTowerPipelineResultText;
        yield return DailyActivityPipelineResultText;
        yield return ActivityMissionsPipelineResultText;
        yield return DailyMgArenaPipelineResultText;
        yield return DailyMissionsPipelineResultText;
        yield return DailyCirclePipelineResultText;
        yield return DailyHarvestPipelineResultText;
        yield return DailyFreeBoostPipelineResultText;
    }

    private TextBlock? PipelineResultTipFor(string id) => id switch
    {
        "maze" => MazePipelineResultText,
        "mainQuest" => MainQuestPipelineResultText,
        "hardMainQuest" => HardMainQuestPipelineResultText,
        "dailyShop" => DailyShopPipelineResultText,
        "dailyFreeGift" => DailyFreeGiftPipelineResultText,
        "dailyExercises" => DailyExercisesPipelineResultText,
        "dailySimulationTower" => DailySimulationTowerPipelineResultText,
        "dailyActivity" => DailyActivityPipelineResultText,
        "activityMissions" => ActivityMissionsPipelineResultText,
        "dailyMgArena" => DailyMgArenaPipelineResultText,
        "dailyMissions" => DailyMissionsPipelineResultText,
        "dailyCircle" => DailyCirclePipelineResultText,
        "dailyHarvest" => DailyHarvestPipelineResultText,
        "dailyFreeBoost" => DailyFreeBoostPipelineResultText,
        _ => null
    };

    private void SetPipelineResultHint(string id, PipelineHintState state, string? detail = null)
    {
        TextBlock? tip = PipelineResultTipFor(id);
        if (tip is null) return;

        tip.Visibility = Visibility.Visible;
        tip.ToolTip = string.IsNullOrWhiteSpace(detail) ? null : detail;
        switch (state)
        {
            case PipelineHintState.Running:
                tip.Text = "执行中…";
                tip.Foreground = new SolidColorBrush(Color.FromRgb(0x3E, 0xA6, 0xF1));
                break;
            case PipelineHintState.Success:
                tip.Text = "成功";
                tip.Foreground = new SolidColorBrush(Color.FromRgb(0x3D, 0xC9, 0x7A));
                break;
            case PipelineHintState.Failure:
                tip.Text = "失败";
                tip.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x6B, 0x6B));
                break;
            case PipelineHintState.Cancelled:
                tip.Text = "已中断";
                tip.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xA8, 0x45));
                break;
        }
    }

    /// <summary>把任务页当前顺序与「纳入一条龙」开关写回配置。</summary>
    private void PersistPipelineSelectionFromUi()
    {
        AutomationConfig config = ConfigStore.Load();
        config.MazeTaskEnabled = MazePipelineToggle.IsChecked == true;
        config.MainQuestTaskEnabled = MainQuestPipelineToggle.IsChecked == true;
        config.HardMainQuestTaskEnabled = HardMainQuestPipelineToggle.IsChecked == true;
        config.DailyShopTaskEnabled = DailyShopPipelineToggle.IsChecked == true;
        config.DailyFreeGiftTaskEnabled = DailyFreeGiftPipelineToggle.IsChecked == true;
        config.DailyExercisesTaskEnabled = DailyExercisesPipelineToggle.IsChecked == true;
        config.DailySimulationTowerTaskEnabled = DailySimulationTowerPipelineToggle.IsChecked == true;
        config.DailyActivityTaskEnabled = DailyActivityPipelineToggle.IsChecked == true;
        config.ActivityMissionsTaskEnabled = ActivityMissionsPipelineToggle.IsChecked == true;
        config.DailyMgArenaTaskEnabled = DailyMgArenaPipelineToggle.IsChecked == true;
        config.DailyMissionsTaskEnabled = DailyMissionsPipelineToggle.IsChecked == true;
        config.DailyCircleTaskEnabled = DailyCirclePipelineToggle.IsChecked == true;
        config.DailyHarvestTaskEnabled = DailyHarvestPipelineToggle.IsChecked == true;
        config.DailyFreeBoostTaskEnabled = DailyFreeBoostPipelineToggle.IsChecked == true;
        config.PipelineTaskOrder = TaskListPanel.Children
            .OfType<FrameworkElement>()
            .Select(card => card.Tag as string)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToList();
        ConfigStore.Save(config);
    }

    private Task<TaskRunResult> RunPipelineTaskOnceAsync(string id, CancellationToken cancellationToken) => id switch
    {
        "maze" => RunMazeCoreAsync(cancellationToken),
        "hardMainQuest" => RunHardMainQuestCoreAsync(cancellationToken),
        "dailyShop" => RunDailyShopCoreAsync(cancellationToken),
        "dailyFreeGift" => RunDailyFreeGiftCoreAsync(cancellationToken),
        "dailyExercises" => RunDailyExercisesCoreAsync(cancellationToken),
        "dailySimulationTower" => RunDailySimulationTowerCoreAsync(cancellationToken),
        "dailyActivity" => RunDailyActivityCoreAsync(cancellationToken),
        "activityMissions" => RunActivityMissionsCoreAsync(cancellationToken),
        "dailyMgArena" => RunDailyMgArenaCoreAsync(cancellationToken),
        "dailyMissions" => RunDailyMissionsCoreAsync(cancellationToken),
        "dailyCircle" => RunDailyCircleCoreAsync(cancellationToken),
        "dailyHarvest" => RunDailyHarvestCoreAsync(cancellationToken),
        "dailyFreeBoost" => RunDailyFreeBoostCoreAsync(cancellationToken),
        _ => RunMainQuestCoreAsync(cancellationToken),
    };

    private Task<TaskRunResult> RunMazeCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new MazeAutomation(PrepareDiagnosticTask("maze"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private async Task<TaskRunResult> RunMainQuestCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new MainQuestAutomation(PrepareDiagnosticTask("mainQuest"), AppendLog);
        await automation.RunOnceAsync(cancellationToken);
        return TaskRunResult.Success();
    }

    private async Task<TaskRunResult> RunHardMainQuestCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new HardMainQuestAutomation(PrepareDiagnosticTask("hardMainQuest"), AppendLog);
        await automation.RunOnceAsync(cancellationToken);
        return TaskRunResult.Success();
    }

    private Task<TaskRunResult> RunDailyShopCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyShopAutomation(PrepareDiagnosticTask("dailyShop"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunDailyFreeGiftCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyFreeGiftAutomation(PrepareDiagnosticTask("dailyFreeGift"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private async Task<TaskRunResult> RunDailyExercisesCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyExercisesAutomation(PrepareDiagnosticTask("dailyExercises"), AppendLog);
        await automation.RunOnceAsync(cancellationToken);
        return TaskRunResult.Success();
    }

    private Task<TaskRunResult> RunDailySimulationTowerCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailySimulationTowerAutomation(PrepareDiagnosticTask("dailySimulationTower"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunActivityMissionsCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new ActivityMissionsAutomation(PrepareDiagnosticTask("activityMissions"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunDailyActivityCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyActivityAutomation(PrepareDiagnosticTask("dailyActivity"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunDailyMgArenaCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyMgArenaAutomation(PrepareDiagnosticTask("dailyMgArena"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunDailyMissionsCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyMissionsAutomation(PrepareDiagnosticTask("dailyMissions"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunDailyCircleCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyCircleAutomation(PrepareDiagnosticTask("dailyCircle"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private Task<TaskRunResult> RunDailyHarvestCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyHarvestAutomation(PrepareDiagnosticTask("dailyHarvest"), AppendLog);
        return automation.RunOnceAsync(cancellationToken);
    }

    private async Task<TaskRunResult> RunDailyFreeBoostCoreAsync(CancellationToken cancellationToken)
    {
        var automation = new DailyFreeBoostAutomation(PrepareDiagnosticTask("dailyFreeBoost"), AppendLog);
        await automation.RunOnceAsync(cancellationToken);
        return TaskRunResult.Success();
    }


    private void BeginDiagnosticRun(bool resume)
    {
        AutomationConfig config = ConfigStore.Load();
        string root = ConfigStore.ResolveDiagnosticRoot(config.DiagnosticDirectory);
        if (!resume)
            WindowCaptureService.ResetScreenshot();
        string runDirectory = _diagnosticSession.BeginRun(root, resume);
        WindowCaptureService.SetArchiveDirectory(Path.Combine(runDirectory, "screenshots"));
        if (!resume)
            AppendLog($"本轮诊断批次：{Path.GetFileName(runDirectory)}");
    }

    private AutomationConfig PrepareDiagnosticTask(string taskKey)
    {
        AutomationConfig config = ConfigStore.Load();
        string root = ConfigStore.ResolveDiagnosticRoot(config.DiagnosticDirectory);
        bool resume = _resumeDiagnosticTask && _diagnosticSession.TaskKey == taskKey;
        _resumeDiagnosticTask = false;
        // 单任务入口若未先 BeginRun，这里兜底；一条龙已在 StartPipeline 建好批次。
        if (_diagnosticSession.RunDirectoryPath is null)
            BeginDiagnosticRun(resume);
        string taskDirectory = _diagnosticSession.Begin(root, taskKey, resume);
        // 仅运行时指向任务目录；ConfigStore.Save 会把根路径写回配置，避免嵌套。
        config.DiagnosticDirectory = taskDirectory;
        AppendLog($"{PipelineTaskDisplayName(taskKey)}诊断目录：{Path.GetFileName(taskDirectory)}");
        return config;
    }

    private void FinishRunSession()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _runCancellation?.Dispose();
        _runCancellation = null;
        // 仅用户点「暂停」时保留可继续；停止键 / 任务自行结束一律清空。
        bool keepPaused = _pauseRequested && !_userStopRequested;
        _isPaused = keepPaused;
        _pauseRequested = false;
        _userStopRequested = false;
        if (!_isPaused)
        {
            _activeTask = ActiveTask.None;
            _pipelineQueue.Clear();
            _pipelineIndex = 0;
        }

        ReloadShopPurchases();
        UpdateRunUi();
        UpdateCaptureUi();
    }

    /// <summary>
    /// 错误自动停止：只截游戏界面到诊断目录，不打包；手动「导出日志」时一并打进 ZIP。
    /// 须在恢复本窗口之前调用（此时游戏仍在前台）。
    /// </summary>
    private void CaptureOnAutoStop(string reason)
    {
        string? directory = _diagnosticSession.DirectoryPath
            ?? _diagnosticSession.RunDirectoryPath;
        AutoStopCapture.SaveErrorUi(directory, TryCaptureGameClientForAutoStop(), reason, AppendLog);
    }

    private BitmapSource? TryCaptureGameClientForAutoStop()
    {
        try
        {
            AutomationConfig config = ConfigStore.Load();
            var capture = new WindowCaptureService();
            GameWindow window = capture.FindWindow(config);
            return capture.CaptureClient(window);
        }
        catch
        {
            return WindowCaptureService.LatestScreenshot?.Image;
        }
    }

    private static string PipelineTaskDisplayName(string id) => id switch
    {
        "maze" => "迷宫探索",
        "hardMainQuest" => "自动困难主线",
        "dailyShop" => "每日商店",
        "dailyFreeGift" => "每日免费礼包",
        "dailyExercises" => "每日演习",
        "dailySimulationTower" => "每日模拟战斗爬塔",
        "dailyActivity" => "每日课外活动",
        "activityMissions" => "活动任务领取",
        "dailyMgArena" => "公式MG竞技",
        "dailyMissions" => "每日任务",
        "dailyCircle" => "每日社团",
        "dailyHarvest" => "每日收菜",
        "dailyFreeBoost" => "每日免费加速",
        "redeem" => "兑换码",
        _ => "自动主线任务"
    };

    private void PauseResumeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isPaused)
        {
            if (_activeTask == ActiveTask.Pipeline)
                _ = StartPipelineAsync();
            else if (_activeTask == ActiveTask.MainQuest)
                _ = StartMainQuestAsync();
            else if (_activeTask == ActiveTask.HardMainQuest)
                _ = StartHardMainQuestAsync();
            else if (_activeTask == ActiveTask.DailyShop)
                _ = StartDailyShopAsync();
            else if (_activeTask == ActiveTask.DailyFreeGift)
                _ = StartDailyFreeGiftAsync();
            else if (_activeTask == ActiveTask.DailyExercises)
                _ = StartDailyExercisesAsync();
            else if (_activeTask == ActiveTask.DailySimulationTower)
                _ = StartDailySimulationTowerAsync();
            else if (_activeTask == ActiveTask.DailyActivity)
                _ = StartDailyActivityAsync();
            else if (_activeTask == ActiveTask.ActivityMissions)
                _ = StartActivityMissionsAsync();
            else if (_activeTask == ActiveTask.DailyMgArena)
                _ = StartDailyMgArenaAsync();
            else if (_activeTask == ActiveTask.DailyMissions)
                _ = StartDailyMissionsAsync();
            else if (_activeTask == ActiveTask.DailyCircle)
                _ = StartDailyCircleAsync();
            else if (_activeTask == ActiveTask.DailyHarvest)
                _ = StartDailyHarvestAsync();
            else if (_activeTask == ActiveTask.DailyFreeBoost)
                _ = StartDailyFreeBoostAsync();
            else
                _ = StartMazeAsync();
            return;
        }

        if (_runCancellation is not null)
        {
            _pauseRequested = true;
            RunMazeButton.IsEnabled = false;
            RunMainQuestButton.IsEnabled = false;
            RunHardMainQuestButton.IsEnabled = false;
            RunDailyShopButton.IsEnabled = false;
            RunDailyFreeGiftButton.IsEnabled = false;
            RunDailyExercisesButton.IsEnabled = false;
            RunDailySimulationTowerButton.IsEnabled = false;
            RunDailyActivityButton.IsEnabled = false;
            RunActivityMissionsButton.IsEnabled = false;
            RunDailyMgArenaButton.IsEnabled = false;
            RunDailyMissionsButton.IsEnabled = false;
            RunDailyCircleButton.IsEnabled = false;
            RunDailyHarvestButton.IsEnabled = false;
            RunDailyFreeBoostButton.IsEnabled = false;
            RunPipelineButton.IsEnabled = false;
            _runCancellation.Cancel();
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        bool wasRunning = _runCancellation is not null || _isPaused ||
            (_captureBootstrapCts is { IsCancellationRequested: false });
        _userStopRequested = true;
        _pauseRequested = false;
        _isPaused = false;
        // 不在这里清空 _activeTask / 队列：等 FinishRunSession，避免停止中被当成空闲再次启动。
        StopButton.IsEnabled = false;
        StopMainQuestButton.IsEnabled = false;
        StopHardMainQuestButton.IsEnabled = false;
        StopDailyShopButton.IsEnabled = false;
        StopDailyFreeGiftButton.IsEnabled = false;
        StopDailyExercisesButton.IsEnabled = false;
        StopDailySimulationTowerButton.IsEnabled = false;
        StopDailyActivityButton.IsEnabled = false;
        StopActivityMissionsButton.IsEnabled = false;
        StopDailyMgArenaButton.IsEnabled = false;
        StopDailyMissionsButton.IsEnabled = false;
        StopDailyCircleButton.IsEnabled = false;
        StopDailyHarvestButton.IsEnabled = false;
        StopDailyFreeBoostButton.IsEnabled = false;
        StopPipelineButton.IsEnabled = false;
        if (wasRunning && _runCancellation is not null && !_runCancellation.IsCancellationRequested)
        {
            int remaining = _activeTask == ActiveTask.Pipeline
                ? Math.Max(0, _pipelineQueue.Count - _pipelineIndex)
                : 1;
            AppendLog(remaining > 1
                ? $"正在停止全部任务（含当前共 {remaining} 项）…"
                : "正在停止当前任务…");
        }

        _captureBootstrapCts?.Cancel();
        _runCancellation?.Cancel();
        UpdateRunUi();
    }

    private void UpdateRunUi()
    {
        bool bootstrapping = _captureBootstrapCts is { IsCancellationRequested: false };
        bool running = _runCancellation is not null;
        bool showControls = running || _isPaused || bootstrapping;
        bool mazeUi = _activeTask == ActiveTask.Maze;
        bool mainQuestUi = _activeTask == ActiveTask.MainQuest;
        bool hardMainQuestUi = _activeTask == ActiveTask.HardMainQuest;
        bool dailyShopUi = _activeTask == ActiveTask.DailyShop;
        bool dailyFreeGiftUi = _activeTask == ActiveTask.DailyFreeGift;
        bool dailyExercisesUi = _activeTask == ActiveTask.DailyExercises;
        bool dailySimulationTowerUi = _activeTask == ActiveTask.DailySimulationTower;
        bool dailyActivityUi = _activeTask == ActiveTask.DailyActivity;
        bool activityMissionsUi = _activeTask == ActiveTask.ActivityMissions;
        bool dailyMgArenaUi = _activeTask == ActiveTask.DailyMgArena;
        bool dailyMissionsUi = _activeTask == ActiveTask.DailyMissions;
        bool dailyCircleUi = _activeTask == ActiveTask.DailyCircle;
        bool dailyHarvestUi = _activeTask == ActiveTask.DailyHarvest;
        bool dailyFreeBoostUi = _activeTask == ActiveTask.DailyFreeBoost;
        bool redeemUi = _activeTask == ActiveTask.Redeem;
        bool pipelineUi = _activeTask == ActiveTask.Pipeline;
        bool idle = !running && !_isPaused;

        RunMazeButton.IsEnabled = idle || mazeUi;
        RunMainQuestButton.IsEnabled = idle || mainQuestUi;
        RunHardMainQuestButton.IsEnabled = idle || hardMainQuestUi;
        RunDailyShopButton.IsEnabled = idle || dailyShopUi;
        RunDailyFreeGiftButton.IsEnabled = idle || dailyFreeGiftUi;
        RunDailyExercisesButton.IsEnabled = idle || dailyExercisesUi;
        RunDailySimulationTowerButton.IsEnabled = idle || dailySimulationTowerUi;
        RunDailyActivityButton.IsEnabled = idle || dailyActivityUi;
        RunActivityMissionsButton.IsEnabled = idle || activityMissionsUi;
        RunDailyMgArenaButton.IsEnabled = idle || dailyMgArenaUi;
        RunDailyMissionsButton.IsEnabled = idle || dailyMissionsUi;
        RunDailyCircleButton.IsEnabled = idle || dailyCircleUi;
        RunDailyHarvestButton.IsEnabled = idle || dailyHarvestUi;
        RunDailyFreeBoostButton.IsEnabled = idle || dailyFreeBoostUi;
        RunPipelineButton.IsEnabled = idle || pipelineUi;
        MazePipelineToggle.IsEnabled = idle;
        MainQuestPipelineToggle.IsEnabled = idle;
        HardMainQuestPipelineToggle.IsEnabled = idle;
        DailyShopPipelineToggle.IsEnabled = idle;
        DailyFreeGiftPipelineToggle.IsEnabled = idle;
        DailyExercisesPipelineToggle.IsEnabled = idle;
        DailySimulationTowerPipelineToggle.IsEnabled = idle;
        DailyActivityPipelineToggle.IsEnabled = idle;
        ActivityMissionsPipelineToggle.IsEnabled = idle;
        DailyMgArenaPipelineToggle.IsEnabled = idle;
        DailyMissionsPipelineToggle.IsEnabled = idle;
        DailyCirclePipelineToggle.IsEnabled = idle;
        DailyHarvestPipelineToggle.IsEnabled = idle;
        DailyFreeBoostPipelineToggle.IsEnabled = idle;

        // 独立暂停键隐藏；运行键兼任暂停/继续，旁边保留停止键。
        PauseResumeButton.Visibility = Visibility.Collapsed;
        PauseMainQuestButton.Visibility = Visibility.Collapsed;
        PauseHardMainQuestButton.Visibility = Visibility.Collapsed;
        PauseDailyShopButton.Visibility = Visibility.Collapsed;
        PauseDailyFreeGiftButton.Visibility = Visibility.Collapsed;
        PauseDailyExercisesButton.Visibility = Visibility.Collapsed;
        PauseDailyActivityButton.Visibility = Visibility.Collapsed;
        PauseActivityMissionsButton.Visibility = Visibility.Collapsed;
        PauseDailyMgArenaButton.Visibility = Visibility.Collapsed;
        PauseDailyMissionsButton.Visibility = Visibility.Collapsed;
        PauseDailyCircleButton.Visibility = Visibility.Collapsed;
        PauseDailyHarvestButton.Visibility = Visibility.Collapsed;
        PauseDailyFreeBoostButton.Visibility = Visibility.Collapsed;
        PausePipelineButton.Visibility = Visibility.Collapsed;

        StopButton.Visibility = showControls && mazeUi ? Visibility.Visible : Visibility.Collapsed;
        StopMainQuestButton.Visibility = showControls && mainQuestUi ? Visibility.Visible : Visibility.Collapsed;
        StopHardMainQuestButton.Visibility = showControls && hardMainQuestUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyShopButton.Visibility = showControls && dailyShopUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyFreeGiftButton.Visibility = showControls && dailyFreeGiftUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyExercisesButton.Visibility = showControls && dailyExercisesUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailySimulationTowerButton.Visibility = showControls && dailySimulationTowerUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyActivityButton.Visibility = showControls && dailyActivityUi ? Visibility.Visible : Visibility.Collapsed;
        StopActivityMissionsButton.Visibility = showControls && activityMissionsUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyMgArenaButton.Visibility = showControls && dailyMgArenaUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyMissionsButton.Visibility = showControls && dailyMissionsUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyCircleButton.Visibility = showControls && dailyCircleUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyHarvestButton.Visibility = showControls && dailyHarvestUi ? Visibility.Visible : Visibility.Collapsed;
        StopDailyFreeBoostButton.Visibility = showControls && dailyFreeBoostUi ? Visibility.Visible : Visibility.Collapsed;
        StopPipelineButton.Visibility = showControls && (pipelineUi || redeemUi) ? Visibility.Visible : Visibility.Collapsed;
        RunPipelineButton.Visibility = Visibility.Visible;

        // 运行中：暂停 + 停止；暂停中：继续(播放) + 停止。
        string runGlyph = !showControls ? FluentPlay : _isPaused ? FluentPlay : FluentPause;
        RunMazeButton.Content = mazeUi && showControls ? runGlyph : FluentPlay;
        RunMainQuestButton.Content = mainQuestUi && showControls ? runGlyph : FluentPlay;
        RunHardMainQuestButton.Content = hardMainQuestUi && showControls ? runGlyph : FluentPlay;
        RunDailyShopButton.Content = dailyShopUi && showControls ? runGlyph : FluentPlay;
        RunDailyFreeGiftButton.Content = dailyFreeGiftUi && showControls ? runGlyph : FluentPlay;
        RunDailyExercisesButton.Content = dailyExercisesUi && showControls ? runGlyph : FluentPlay;
        RunDailySimulationTowerButton.Content = dailySimulationTowerUi && showControls ? runGlyph : FluentPlay;
        RunDailyActivityButton.Content = dailyActivityUi && showControls ? runGlyph : FluentPlay;
        RunActivityMissionsButton.Content = activityMissionsUi && showControls ? runGlyph : FluentPlay;
        RunDailyMgArenaButton.Content = dailyMgArenaUi && showControls ? runGlyph : FluentPlay;
        RunDailyMissionsButton.Content = dailyMissionsUi && showControls ? runGlyph : FluentPlay;
        RunDailyCircleButton.Content = dailyCircleUi && showControls ? runGlyph : FluentPlay;
        RunDailyHarvestButton.Content = dailyHarvestUi && showControls ? runGlyph : FluentPlay;
        RunDailyFreeBoostButton.Content = dailyFreeBoostUi && showControls ? runGlyph : FluentPlay;
        RunMazeButton.ToolTip = mazeUi && running ? "暂停" : mazeUi && _isPaused ? "继续" : "运行";
        RunMainQuestButton.ToolTip = mainQuestUi && running ? "暂停" : mainQuestUi && _isPaused ? "继续" : "运行";
        RunHardMainQuestButton.ToolTip = hardMainQuestUi && running ? "暂停" : hardMainQuestUi && _isPaused ? "继续" : "运行";
        RunDailyShopButton.ToolTip = dailyShopUi && running ? "暂停" : dailyShopUi && _isPaused ? "继续" : "运行";
        RunDailyFreeGiftButton.ToolTip = dailyFreeGiftUi && running ? "暂停" : dailyFreeGiftUi && _isPaused ? "继续" : "运行";
        RunDailyExercisesButton.ToolTip = dailyExercisesUi && running ? "暂停" : dailyExercisesUi && _isPaused ? "继续" : "运行";
        RunDailySimulationTowerButton.ToolTip = dailySimulationTowerUi && running ? "暂停" : dailySimulationTowerUi && _isPaused ? "继续" : "运行";
        RunDailyActivityButton.ToolTip = dailyActivityUi && running ? "暂停" : dailyActivityUi && _isPaused ? "继续" : "运行";
        RunActivityMissionsButton.ToolTip = activityMissionsUi && running ? "暂停" : activityMissionsUi && _isPaused ? "继续" : "运行";
        RunDailyMgArenaButton.ToolTip = dailyMgArenaUi && running ? "暂停" : dailyMgArenaUi && _isPaused ? "继续" : "运行";
        RunDailyMissionsButton.ToolTip = dailyMissionsUi && running ? "暂停" : dailyMissionsUi && _isPaused ? "继续" : "运行";
        RunDailyCircleButton.ToolTip = dailyCircleUi && running ? "暂停" : dailyCircleUi && _isPaused ? "继续" : "运行";
        RunDailyHarvestButton.ToolTip = dailyHarvestUi && running ? "暂停" : dailyHarvestUi && _isPaused ? "继续" : "运行";
        RunDailyFreeBoostButton.ToolTip = dailyFreeBoostUi && running ? "暂停" : dailyFreeBoostUi && _isPaused ? "继续" : "运行";
        RunPipelineButton.Content = pipelineUi && running ? "暂停"
            : pipelineUi && _isPaused ? "继续"
            : "运行";

        StopButton.Content = FluentStop;
        StopMainQuestButton.Content = FluentStop;
        StopHardMainQuestButton.Content = FluentStop;
        StopDailyShopButton.Content = FluentStop;
        StopDailyFreeGiftButton.Content = FluentStop;
        StopDailyExercisesButton.Content = FluentStop;
        StopDailySimulationTowerButton.Content = FluentStop;
        StopDailyActivityButton.Content = FluentStop;
        StopActivityMissionsButton.Content = FluentStop;
        StopDailyMgArenaButton.Content = FluentStop;
        StopDailyMissionsButton.Content = FluentStop;
        StopDailyCircleButton.Content = FluentStop;
        StopDailyHarvestButton.Content = FluentStop;
        StopDailyFreeBoostButton.Content = FluentStop;
        StopPipelineButton.Content = FluentStop;
        StopButton.ToolTip = "停止";
        StopMainQuestButton.ToolTip = "停止";
        StopHardMainQuestButton.ToolTip = "停止";
        StopDailyShopButton.ToolTip = "停止";
        StopDailyFreeGiftButton.ToolTip = "停止";
        StopDailyExercisesButton.ToolTip = "停止";
        StopDailySimulationTowerButton.ToolTip = "停止";
        StopDailyActivityButton.ToolTip = "停止";
        StopActivityMissionsButton.ToolTip = "停止";
        StopDailyMgArenaButton.ToolTip = "停止";
        StopDailyMissionsButton.ToolTip = "停止";
        StopDailyCircleButton.ToolTip = "停止";
        StopDailyHarvestButton.ToolTip = "停止";
        StopDailyFreeBoostButton.ToolTip = "停止";
        StopPipelineButton.ToolTip = "停止";
        StopButton.IsEnabled = true;
        StopMainQuestButton.IsEnabled = true;
        StopHardMainQuestButton.IsEnabled = true;
        StopDailyShopButton.IsEnabled = true;
        StopDailyFreeGiftButton.IsEnabled = true;
        StopDailyExercisesButton.IsEnabled = true;
        StopDailySimulationTowerButton.IsEnabled = true;
        StopDailyActivityButton.IsEnabled = true;
        StopActivityMissionsButton.IsEnabled = true;
        StopDailyMgArenaButton.IsEnabled = true;
        StopDailyMissionsButton.IsEnabled = true;
        StopDailyCircleButton.IsEnabled = true;
        StopDailyHarvestButton.IsEnabled = true;
        StopDailyFreeBoostButton.IsEnabled = true;
        StopPipelineButton.IsEnabled = true;

        MazeStatusText.Text = mazeUi && running ? "迷宫探索运行中。"
            : mazeUi && _isPaused ? "迷宫探索已暂停。"
            : _captureSession.IsRunning ? "截图器已就绪。" : "等待截图器启动。";
        MainQuestStatusText.Text = mainQuestUi && running ? "自动主线运行中。"
            : mainQuestUi && _isPaused ? "自动主线已暂停。"
            : "";
        HardMainQuestStatusText.Text = hardMainQuestUi && running ? "困难主线运行中。"
            : hardMainQuestUi && _isPaused ? "困难主线已暂停。"
            : "";
        DailyShopStatusText.Text = dailyShopUi && running ? "每日商店运行中。"
            : dailyShopUi && _isPaused ? "每日商店已暂停。"
            : "";
        DailyFreeGiftStatusText.Text = dailyFreeGiftUi && running ? "每日免费礼包运行中。"
            : dailyFreeGiftUi && _isPaused ? "每日免费礼包已暂停。"
            : "";
        DailyExercisesStatusText.Text = dailyExercisesUi && running ? "每日演习运行中。"
            : dailyExercisesUi && _isPaused ? "每日演习已暂停。"
            : "";
        DailySimulationTowerStatusText.Text = dailySimulationTowerUi && running ? "每日模拟战斗爬塔运行中。"
            : dailySimulationTowerUi && _isPaused ? "每日模拟战斗爬塔已暂停。"
            : "";
        ActivityMissionsStatusText.Text = activityMissionsUi && running ? "活动任务领取运行中。"
            : activityMissionsUi && _isPaused ? "活动任务领取已暂停。"
            : "";
        ActivityMissionsStatusText.Visibility = string.IsNullOrEmpty(ActivityMissionsStatusText.Text)
            ? Visibility.Collapsed : Visibility.Visible;
        DailyActivityStatusText.Text = dailyActivityUi && running ? "每日课外活动运行中。"
            : dailyActivityUi && _isPaused ? "每日课外活动已暂停。"
            : "";
        DailyActivityStatusText.Visibility = string.IsNullOrEmpty(DailyActivityStatusText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        DailyMgArenaStatusText.Text = dailyMgArenaUi && running ? "公式MG竞技运行中。"
            : dailyMgArenaUi && _isPaused ? "公式MG竞技已暂停。"
            : "";
        DailyMgArenaStatusText.Visibility = string.IsNullOrEmpty(DailyMgArenaStatusText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        DailyMissionsStatusText.Text = dailyMissionsUi && running ? "每日任务运行中。"
            : dailyMissionsUi && _isPaused ? "每日任务已暂停。"
            : "";
        DailyCircleStatusText.Text = dailyCircleUi && running ? "每日社团运行中。"
            : dailyCircleUi && _isPaused ? "每日社团已暂停。"
            : "";
        DailyHarvestStatusText.Text = dailyHarvestUi && running ? "每日收菜运行中。"
            : dailyHarvestUi && _isPaused ? "每日收菜已暂停。"
            : "";
        DailyHarvestStatusText.Visibility = string.IsNullOrEmpty(DailyHarvestStatusText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        DailyFreeBoostStatusText.Text = dailyFreeBoostUi && running ? "每日免费加速运行中。"
            : dailyFreeBoostUi && _isPaused ? "每日免费加速已暂停。"
            : "";
        DailyFreeBoostStatusText.Visibility = string.IsNullOrEmpty(DailyFreeBoostStatusText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        // 单项任务启动后，首页「启动」同步变为「停止」。
        UpdateCaptureUi();
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            var updater = new AppUpdateService();
            UpdateCheckResult result = await updater.CheckAsync(respectIgnore: true);
            if (result.Kind == UpdateCheckKind.Available && result.Latest is not null)
            {
                AppendLog(result.Message);
                if (AppInstance.IsCliScheduled)
                {
                    AppendLog("命令行调度：跳过更新弹窗。");
                    return;
                }

                var dialog = new UpdateAvailableWindow(result.Current, result.Latest, updater) { Owner = this };
                dialog.ShowDialog();
                if (dialog.ResultChoice == UpdateAvailableWindow.Choice.IgnoreLine)
                    AppendLog($"已忽略 {AppUpdateService.FormatLine(result.Latest.Version.Major, result.Latest.Version.Minor)} 更新提示。");
                RefreshUpdateSettingsUi();
            }
            else if (result.Kind == UpdateCheckKind.SuppressedByIgnore)
            {
                AppendLog(result.Message);
            }
        }
        catch (Exception ex)
        {
            AppendLog("检查更新失败：" + ex.Message);
        }
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            var updater = new AppUpdateService();
            UpdateCheckResult result = await updater.CheckAsync(respectIgnore: false);
            UpdateStatusText.Text = result.Message;
            AppendLog(result.Message);

            if (result.Kind == UpdateCheckKind.Available && result.Latest is not null)
            {
                var dialog = new UpdateAvailableWindow(result.Current, result.Latest, updater) { Owner = this };
                dialog.ShowDialog();
                if (dialog.ResultChoice == UpdateAvailableWindow.Choice.IgnoreLine)
                    AppendLog($"已忽略 {AppUpdateService.FormatLine(result.Latest.Version.Major, result.Latest.Version.Minor)} 更新提示。");
            }
            else if (result.Kind == UpdateCheckKind.UpToDate)
            {
                MessageBox.Show(this, result.Message, "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            RefreshUpdateSettingsUi();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "检查失败：" + ex.Message;
            AppendLog("检查更新失败：" + ex.Message);
            MessageBox.Show(this, "检查更新失败：\n" + ex.Message, "检查更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void OpenReleasesButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = GitHubReleaseClient.ReleasesPageUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开发布页：\n" + ex.Message, "软件更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshUpdateSettingsUi()
    {
        if (UpdateCurrentVersionText is null)
            return;
        AppVersion current = AppUpdateService.GetCurrentVersion();
        UpdateCurrentVersionText.Text = $"当前版本：{current}";
        AutomationConfig config = ConfigStore.Load();
        string? ignoredLine = AppUpdateService.GetIgnoredLineLabel(config);
        if (ignoredLine is not null)
            UpdateStatusText.Text = $"已忽略 {ignoredLine} 更新提示；出现更高小版本时会再次提醒。";
    }

    private void LoadSettings()
    {
        AutomationConfig config = ConfigStore.Load();
        RefreshUpdateSettingsUi();
        LaunchGameCheckBox.IsChecked = config.LaunchGameWithCapture;
        EnsureGamePathResolved();
        SetMazeRunLimitCombo(config.MazeRunLimit);
        string difficultyMode = MazeDifficultyRunner.NormalizeMode(config.MazeDifficultyMode);
        DifficultyKeepRadio.IsChecked = difficultyMode == "keep";
        DifficultyCustomRadio.IsChecked = difficultyMode == "custom";
        DifficultyTowerRadio.IsChecked = difficultyMode == "tower";
        DifficultyTargetBox.Text = config.MazeDifficultyTarget.ToString();
        DifficultyTargetBox.IsEnabled = DifficultyCustomRadio.IsChecked == true;
        TreasurePriorityList.Items.Clear();
        foreach (string key in config.TreasurePriority)
            TreasurePriorityList.Items.Add(TreasureNames.TryGetValue(key, out string? display) ? display : key);
        if (TreasurePriorityList.Items.Count > 0) TreasurePriorityList.SelectedIndex = 0;
        PauseHotkeyBox.Text = config.PauseHotkey;
        StopHotkeyBox.Text = config.StopHotkey;
        DiagnosticModeCheckBox.IsChecked = config.SaveDiagnostics;
        _suppressRedeemPromptToggle = true;
        RedeemPromptCheckBox.IsChecked = config.RedeemPromptOnNewCodes;
        _suppressRedeemPromptToggle = false;
        _suppressPipelineToggle = true;
        MazePipelineToggle.IsChecked = config.MazeTaskEnabled;
        MainQuestPipelineToggle.IsChecked = config.MainQuestTaskEnabled;
        HardMainQuestPipelineToggle.IsChecked = config.HardMainQuestTaskEnabled;
        DailyShopPipelineToggle.IsChecked = config.DailyShopTaskEnabled;
        DailyFreeGiftPipelineToggle.IsChecked = config.DailyFreeGiftTaskEnabled;
        DailyExercisesPipelineToggle.IsChecked = config.DailyExercisesTaskEnabled;
        DailySimulationTowerPipelineToggle.IsChecked = config.DailySimulationTowerTaskEnabled;
        DailyActivityPipelineToggle.IsChecked = config.DailyActivityTaskEnabled;
        ActivityMissionsPipelineToggle.IsChecked = config.ActivityMissionsTaskEnabled;
        DailyMgArenaPipelineToggle.IsChecked = config.DailyMgArenaTaskEnabled;
        DailyMissionsPipelineToggle.IsChecked = config.DailyMissionsTaskEnabled;
        DailyCirclePipelineToggle.IsChecked = config.DailyCircleTaskEnabled;
        DailyHarvestPipelineToggle.IsChecked = config.DailyHarvestTaskEnabled;
        DailyFreeBoostPipelineToggle.IsChecked = config.DailyFreeBoostTaskEnabled;
        _suppressPipelineToggle = false;
        ApplyTaskListOrder(config.PipelineTaskOrder);
        UpdateCaptureUi();
        UpdateRunUi();
    }

    private void PipelineTaskToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressPipelineToggle) return;
        // 开关与当前拖拽顺序一并写回，避免只存开关把界面顺序冲掉。
        PersistPipelineSelectionFromUi();
    }

    private void TaskCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _taskDragPending = false;
        _taskDragSource = null;
        if (_runCancellation is not null || _isPaused)
            return;
        if (e.OriginalSource is DependencyObject origin &&
            (FindAncestor<Button>(origin) is not null || FindAncestor<CheckBox>(origin) is not null))
            return;
        if (sender is not Border card)
            return;
        _taskDragSource = card;
        _taskDragStart = e.GetPosition(this);
        _taskDragPending = true;
    }

    private void TaskCard_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _taskDragPending = false;
        _taskDragSource = null;
    }

    private void TaskCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_taskDragPending || _taskDragSource is null || e.LeftButton != MouseButtonState.Pressed)
            return;
        if (_runCancellation is not null || _isPaused)
            return;
        Point now = e.GetPosition(this);
        if (Math.Abs(now.X - _taskDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(now.Y - _taskDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _taskDragPending = false;
        string id = _taskDragSource.Tag as string ?? "";
        Border dragged = _taskDragSource;
        dragged.Opacity = 0.55;
        try
        {
            DragDrop.DoDragDrop(dragged, id, DragDropEffects.Move);
        }
        finally
        {
            dragged.Opacity = 1;
            ClearTaskDropHighlight();
            _taskDragSource = null;
        }
    }

    private void TaskList_DragOver(object sender, DragEventArgs e)
    {
        if (!CanReorderTasks(e))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        UpdateTaskDropHighlight(GetTaskDropIndex(e));
    }

    private void TaskList_DragLeave(object sender, DragEventArgs e)
    {
        Point p = e.GetPosition(TaskListPanel);
        if (p.X < 0 || p.Y < 0 || p.X > TaskListPanel.ActualWidth || p.Y > TaskListPanel.ActualHeight)
            ClearTaskDropHighlight();
    }

    private void TaskList_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ClearTaskDropHighlight();
        if (!CanReorderTasks(e))
            return;
        string id = (e.Data.GetData(typeof(string)) as string) ?? "";
        UIElement? source = FindTaskCard(id);
        if (source is null)
            return;
        int from = TaskListPanel.Children.IndexOf(source);
        int to = GetTaskDropIndex(e);
        if (from < 0)
            return;
        if (from < to)
            to--;
        if (to == from || to < 0 || to >= TaskListPanel.Children.Count)
            return;
        TaskListPanel.Children.Remove(source);
        TaskListPanel.Children.Insert(to, source);
        PersistTaskListOrder();
    }

    private bool CanReorderTasks(DragEventArgs e) =>
        _runCancellation is null && !_isPaused && e.Data.GetDataPresent(typeof(string));

    private int GetTaskDropIndex(DragEventArgs e)
    {
        Point pos = e.GetPosition(TaskListPanel);
        for (int i = 0; i < TaskListPanel.Children.Count; i++)
        {
            if (TaskListPanel.Children[i] is not FrameworkElement child)
                continue;
            Point top = child.TranslatePoint(default, TaskListPanel);
            if (pos.Y < top.Y + child.ActualHeight / 2)
                return i;
        }
        return TaskListPanel.Children.Count;
    }

    private void UpdateTaskDropHighlight(int insertIndex)
    {
        ClearTaskDropHighlight();
        if (insertIndex < TaskListPanel.Children.Count && TaskListPanel.Children[insertIndex] is Border before)
        {
            before.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3E, 0xA6, 0xF1));
            before.BorderThickness = new Thickness(0, 2, 0, 0);
            return;
        }
        if (TaskListPanel.Children.Count > 0 && TaskListPanel.Children[^1] is Border last)
        {
            last.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3E, 0xA6, 0xF1));
            last.BorderThickness = new Thickness(0, 0, 0, 2);
        }
    }

    private void ClearTaskDropHighlight()
    {
        foreach (UIElement child in TaskListPanel.Children)
        {
            if (child is not Border card)
                continue;
            card.BorderBrush = Brushes.Transparent;
            card.BorderThickness = new Thickness(0);
        }
    }

    private UIElement? FindTaskCard(string id)
    {
        foreach (UIElement child in TaskListPanel.Children)
        {
            if (child is FrameworkElement el &&
                string.Equals(el.Tag as string, id, StringComparison.OrdinalIgnoreCase))
                return child;
        }
        return null;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void PersistTaskListOrder()
    {
        // 与开关持久化共用同一路径，确保顺序写入 config.json 后重启仍生效。
        PersistPipelineSelectionFromUi();
    }

    private void ApplyTaskListOrder(IEnumerable<string> order)
    {
        Dictionary<string, UIElement> cards = new(StringComparer.OrdinalIgnoreCase)
        {
            ["maze"] = MazeTaskCard,
            ["mainQuest"] = MainQuestTaskCard,
            ["hardMainQuest"] = HardMainQuestTaskCard,
            ["dailyShop"] = DailyShopTaskCard,
            ["dailyFreeGift"] = DailyFreeGiftTaskCard,
            ["dailyExercises"] = DailyExercisesTaskCard,
            ["dailySimulationTower"] = DailySimulationTowerTaskCard,
            ["dailyActivity"] = DailyActivityTaskCard,
            ["activityMissions"] = ActivityMissionsTaskCard,
            ["dailyMgArena"] = DailyMgArenaTaskCard,
            ["dailyMissions"] = DailyMissionsTaskCard,
            ["dailyCircle"] = DailyCircleTaskCard,
            ["dailyHarvest"] = DailyHarvestTaskCard,
            ["dailyFreeBoost"] = DailyFreeBoostTaskCard
        };
        TaskListPanel.Children.Clear();
        foreach (string id in AutomationConfig.NormalizePipelineTaskOrder(order))
        {
            if (cards.TryGetValue(id, out UIElement? card))
                TaskListPanel.Children.Add(card);
        }
    }

    private void InitializeMazeRunLimitCombo()
    {
        MazeRunLimitCombo.Items.Clear();
        MazeRunLimitCombo.Items.Add("无限");
        foreach (int n in new[] { 1, 2, 3, 5, 10, 20, 30, 50, 100 })
            MazeRunLimitCombo.Items.Add(n.ToString());
    }

    private void MazeRunLimitCombo_Loaded(object sender, RoutedEventArgs e)
    {
        WireMazeRunLimitEditableBox();
    }

    private void WireMazeRunLimitEditableBox()
    {
        if (MazeRunLimitCombo.Template?.FindName("PART_EditableTextBox", MazeRunLimitCombo) is not TextBox box)
            return;
        box.PreviewTextInput -= MazeRunLimitEditable_PreviewTextInput;
        box.PreviewTextInput += MazeRunLimitEditable_PreviewTextInput;
        box.PreviewKeyDown -= MazeRunLimitEditable_PreviewKeyDown;
        box.PreviewKeyDown += MazeRunLimitEditable_PreviewKeyDown;
        DataObject.RemovePastingHandler(box, MazeRunLimitEditable_Pasting);
        DataObject.AddPastingHandler(box, MazeRunLimitEditable_Pasting);
        InputMethod.SetIsInputMethodEnabled(box, false);
        box.MaxLength = 4;
    }

    private void MazeRunLimitEditable_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox box)
            return;
        // 仅允许数字；从「无限」开始敲数字时先清空再填入。
        if (string.IsNullOrEmpty(e.Text) || !e.Text.All(char.IsDigit))
        {
            e.Handled = true;
            return;
        }

        if (box.Text is "无限" or "∞")
        {
            box.Text = e.Text;
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        }
    }

    private void MazeRunLimitEditable_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space)
            e.Handled = true;
    }

    private void MazeRunLimitEditable_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.Text))
        {
            e.CancelCommand();
            return;
        }

        string text = (e.DataObject.GetData(DataFormats.Text) as string ?? "").Trim();
        if (text.Length == 0 || !text.All(char.IsDigit))
            e.CancelCommand();
    }

    private static string FormatMazeRunLimit(int limit) => limit <= 0 ? "无限" : limit.ToString();

    private static int ParseMazeRunLimitText(string? text, int fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback;
        string t = text.Trim();
        if (t is "无限" or "∞" or "0")
            return 0;
        return int.TryParse(t, out int n) && n >= 0 ? n : fallback;
    }

    private void SetMazeRunLimitCombo(int limit)
    {
        _suppressMazeRunLimit = true;
        try
        {
            string display = FormatMazeRunLimit(limit);
            MazeRunLimitCombo.SelectedIndex = MazeRunLimitCombo.Items.IndexOf(display);
            MazeRunLimitCombo.Text = display;
            if (MazeRunLimitCombo.Template?.FindName("PART_EditableTextBox", MazeRunLimitCombo) is TextBox box)
                box.Text = display;
        }
        finally
        {
            _suppressMazeRunLimit = false;
        }
    }

    private void MazeRunLimitCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppressMazeRunLimit) return;
        if (MazeRunLimitCombo.SelectedItem is string selected)
        {
            MazeRunLimitCombo.Text = selected;
            if (MazeRunLimitCombo.Template?.FindName("PART_EditableTextBox", MazeRunLimitCombo) is TextBox box)
                box.Text = selected;
        }
        PersistMazeSettings(quiet: true);
    }

    private void MazeRunLimitCombo_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsLoaded || _suppressMazeRunLimit) return;
        PersistMazeSettings(quiet: true);
        // 把用户填的 0 规范化成「无限」显示。
        AutomationConfig config = ConfigStore.Load();
        SetMazeRunLimitCombo(config.MazeRunLimit);
    }

    private void DifficultyMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        DifficultyTargetBox.IsEnabled = DifficultyCustomRadio.IsChecked == true;
        PersistMazeSettings();
    }
    private void DifficultyTargetBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => PersistMazeSettings();

    private void PersistMazeSettings(bool quiet = false)
    {
        AutomationConfig config = ConfigStore.Load();
        string raw = MazeRunLimitCombo.Template?.FindName("PART_EditableTextBox", MazeRunLimitCombo) is TextBox box
            ? box.Text
            : MazeRunLimitCombo.Text;
        int limit = ParseMazeRunLimitText(raw, config.MazeRunLimit);
        if (!int.TryParse(DifficultyTargetBox.Text.Trim(), out int target) || target is < 1 or > 999) target = config.MazeDifficultyTarget;
        config.MazeRunLimit = limit;
        config.MazeDifficultyMode =
            DifficultyTowerRadio.IsChecked == true ? "tower"
            : DifficultyCustomRadio.IsChecked == true ? "custom"
            : "keep";
        config.MazeDifficultyTarget = target;
        config.TreasurePriority = TreasurePriorityList.Items.Cast<string>()
            .Select(display => TreasureNames.FirstOrDefault(item => item.Value == display).Key ?? display).ToList();
        ConfigStore.Save(config);
        if (!quiet) AppendLog("迷宫设置已保存。");
    }

    private void MovePriorityUp_Click(object sender, RoutedEventArgs e) => MovePriority(-1);
    private void MovePriorityDown_Click(object sender, RoutedEventArgs e) => MovePriority(1);
    private void MovePriorityTop_Click(object sender, RoutedEventArgs e) => MovePriorityToTop();
    private void MovePriority(int offset)
    {
        int from = TreasurePriorityList.SelectedIndex, to = from + offset;
        if (from < 0 || to < 0 || to >= TreasurePriorityList.Items.Count) return;
        object item = TreasurePriorityList.Items[from];
        TreasurePriorityList.Items.RemoveAt(from);
        TreasurePriorityList.Items.Insert(to, item);
        TreasurePriorityList.SelectedIndex = to;
        PersistMazeSettings();
    }

    private void MovePriorityToTop()
    {
        int from = TreasurePriorityList.SelectedIndex;
        if (from <= 0) return;
        object item = TreasurePriorityList.Items[from];
        TreasurePriorityList.Items.RemoveAt(from);
        TreasurePriorityList.Items.Insert(0, item);
        TreasurePriorityList.SelectedIndex = 0;
        PersistMazeSettings();
    }

    private void DiagnosticModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        AutomationConfig config = ConfigStore.Load();
        config.SaveDiagnostics = DiagnosticModeCheckBox.IsChecked == true;
        ConfigStore.Save(config);
    }

    private void HotkeyBoxes_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        PersistHotkeysFromBoxes();
    }

    private void SelectLocatorTemplateButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择要定位的模板图片", Filter = "图像文件|*.png;*.jpg;*.jpeg;*.bmp" };
        if (dialog.ShowDialog(this) == true) LocatorTemplatePathBox.Text = dialog.FileName;
    }

    private async void LocateTemplateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(LocatorTemplatePathBox.Text)) { LocatorResultText.Text = "请先选择有效的模板图片。"; return; }
        try
        {
            using var stream = File.OpenRead(LocatorTemplatePathBox.Text);
            BitmapSource template = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            template.Freeze();
            AutomationConfig config = ConfigStore.Load();
            var screen = new ScreenAutomation(config, AppendLog);
            GameWindow window = screen.FindWindow(config.WindowTitleKeyword);
            screen.EnsureUsableViewport(window);
            ScreenRect viewport = screen.Viewport(window);
            BitmapSource image = screen.Capture.Capture(window, viewport);
            CaptureGeometry geometry = screen.Geometry(window);
            int width = Math.Max(1, (int)Math.Round(template.PixelWidth / geometry.ScaleX));
            int height = Math.Max(1, (int)Math.Round(template.PixelHeight / geometry.ScaleY));
            ImageLocationResult match = await Task.Run(() => new ImageLocator().Locate(image, template, width, height));
            const int pad = 12;
            int left = Math.Max(0, match.X - pad), top = Math.Max(0, match.Y - pad);
            int right = Math.Min(1920, match.X + match.Width + pad), bottom = Math.Min(1080, match.Y + match.Height + pad);
            LocatorResultText.Text = $"分数 {match.Score:F4}；推荐 TopLeft: ({left}, {top})，Size: ({right - left}, {bottom - top})。";
        }
        catch (Exception exception) { LocatorResultText.Text = "定位失败：" + exception.Message; }
    }

    private async void OpenCloneButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppInstance.IsRoot)
        {
            MessageBox.Show(this, "当前已是桌面分身实例，无需再打开分身窗口。", "桌面分身",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ChildSessionService? service = App.SharedChildSessionService;
        if (service is null)
        {
            MessageBox.Show(this, "桌面分身服务未初始化。", "桌面分身",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppendLog("正在启动桌面分身…");
        await service.ShowWindowAndStartAsync();
    }

    private void WindowFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Border frame)
            return;
        frame.Clip = new RectangleGeometry(
            new Rect(0, 0, frame.ActualWidth, frame.ActualHeight),
            frame.CornerRadius.TopLeft,
            frame.CornerRadius.TopLeft);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else DragMove();
    }
    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    /// <summary>分身已拉起并主动交接时，允许关掉主界面（只留分身观看窗）。</summary>
    internal bool AllowCloseWhileChildSessionActive { get; set; }

    /// <summary>关主窗前已请求顺带注销桌面分身，避免二次进入清理逻辑。</summary>
    private bool _closingAfterChildCleanup;

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        // 分身交接关主窗：只留观看窗，不在这里注销会话。
        if (AllowCloseWhileChildSessionActive || _closingAfterChildCleanup)
        {
            PersistMazeSettings(quiet: true);
            PersistShopPurchases(quiet: true);
            PersistPipelineSelectionFromUi();
            _runCancellation?.Cancel();
            if (_captureSession.IsRunning) _captureSession.Stop();
            ReleaseHotkeys();
            return;
        }

        // 本进程确实管着分身时，关主程序顺带注销并关掉观看窗（不再弹「请先关分身」）。
        // 系统残留 Child Session 不算「已启动」，不拦截关闭；真正退出时 Dispose 仍会尝试清理。
        ChildSessionService? childService = AppInstance.IsRoot ? App.SharedChildSessionService : null;
        if (childService?.IsManagedByThisProcess() == true)
        {
            e.Cancel = true;
            AppendLog("正在关闭桌面分身并退出…");
            try
            {
                await childService.ShutdownForAppExitAsync();
            }
            catch (Exception ex)
            {
                AppendLog("关闭桌面分身时出错：" + ex.Message);
            }

            _closingAfterChildCleanup = true;
            AllowCloseWhileChildSessionActive = true;
            Close();
            return;
        }

        PersistMazeSettings(quiet: true);
        PersistShopPurchases(quiet: true);
        PersistPipelineSelectionFromUi();
        _runCancellation?.Cancel();
        if (_captureSession.IsRunning) _captureSession.Stop();
        ReleaseHotkeys();
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        try
        {
            lock (_logFileLock)
            {
                string path = string.IsNullOrWhiteSpace(_sessionLogPath)
                    ? ConfigStore.EnsureLogFilePath()
                    : _sessionLogPath;
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch { /* 日志落盘失败不影响主流程 */ }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLogToUi(line));
            return;
        }
        AppendLogToUi(line);
    }

    private void AppendLogToUi(string line)
    {
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    /// <summary>
    /// 重新开始任务/一条龙：清空界面日志并新开日志文件。暂停后继续则保留。
    /// </summary>
    private void BeginRunLogSession(bool resume)
    {
        if (resume)
            return;

        void ClearUi()
        {
            LogBox.Clear();
        }

        if (Dispatcher.CheckAccess())
            ClearUi();
        else
            Dispatcher.Invoke(ClearUi);

        Directory.CreateDirectory(ConfigStore.LogsDirectory);
        string path = Path.Combine(
            ConfigStore.LogsDirectory,
            $"Better-Muv-run-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        lock (_logFileLock)
            _sessionLogPath = path;

        AppendLog("版本：" + GetAppVersion());
        AppendLog("本轮日志文件：" + path);
    }
}
