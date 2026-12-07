namespace BetterMuv.Core;

public static class ConfigStore
{
    public static string UserDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Better-Muv");

    public static string UserConfigPath { get; } = Path.Combine(UserDirectory, "config.json");

    public static string BundledConfigPath { get; } =
        Path.Combine(AppContext.BaseDirectory, "config.json");

    public static string LogsDirectory { get; } = Path.Combine(UserDirectory, "logs");

    public static string ExportsDirectory { get; } = Path.Combine(UserDirectory, "exports");

    /// <summary>
    /// 使用用户目录中的 config.json；若不存在则从程序目录默认配置复制。
    /// </summary>
    public static string EnsureUserConfigPath()
    {
        Directory.CreateDirectory(UserDirectory);
        if (!File.Exists(UserConfigPath))
        {
            if (!File.Exists(BundledConfigPath))
                throw new FileNotFoundException("找不到默认配置文件。", BundledConfigPath);
            File.Copy(BundledConfigPath, UserConfigPath, overwrite: false);
        }

        return UserConfigPath;
    }

    /// <summary>按日期滚动的日志文件路径，目录不存在时自动创建。</summary>
    public static string EnsureLogFilePath(DateTime? date = null)
    {
        Directory.CreateDirectory(LogsDirectory);
        DateTime day = date ?? DateTime.Now;
        return Path.Combine(LogsDirectory, $"Better-Muv-{day:yyyyMMdd}.log");
    }

    public static AutomationConfig Load()
    {
        AutomationConfig config = AutomationConfig.Load(EnsureUserConfigPath());
        // 旧版窄条 ROI 无法容纳新版按钮模板及窗口布局偏移。
        if (config.RouteSelectionSize.Width == 181 && config.RouteSelectionSize.Height == 37)
        {
            config.RouteSelectionTopLeft = new ConfigPoint(1500, 880);
            config.RouteSelectionSize = new ConfigSize(360, 180);
        }
        // 使用非短路 OR，确保一次启动会执行全部迁移，而非首个变更后跳过其余迁移。
        if (MigrateShopEntryDefaults(config) | MigrateTreasureRecognitionDefaults(config) | MigrateExecutionDefaults(config) |
            MigrateDiagnosticDirectory(config) | MigrateDailyActivityRoiDefaults(config) |
            MigrateMgArenaClickDefaults(config) | MigratePipelineTaskOrderDefaults(config) |
            MigrateActivityMissionsRoiDefaults(config))
            Save(config);
        return config;
    }

    /// <summary>活动任务：旧搜索区偏窄；补主页開催中横幅兜底点。</summary>
    private static bool MigrateActivityMissionsRoiDefaults(AutomationConfig config)
    {
        bool changed = false;
        if (config.ActivityMissionsEntryTopLeft is { X: 40, Y: 680 } &&
            config.ActivityMissionsEntrySize is { Width: 900, Height: 260 })
        {
            config.ActivityMissionsEntryTopLeft = new ConfigPoint(40, 620);
            config.ActivityMissionsEntrySize = new ConfigSize(980, 340);
            changed = true;
        }

        if (config.ActivityMissionsHomeBannerClick is { X: 0, Y: 0 })
        {
            config.ActivityMissionsHomeBannerClick = new ConfigPoint(1520, 800);
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// 旧版内置默认 → 新默认；自定义顺序保留，但会把落在每日任务后的课外活动提前。
    /// </summary>
    private static bool MigratePipelineTaskOrderDefaults(AutomationConfig config)
    {
        if (AutomationConfig.IsLegacyDefaultPipelineTaskOrder(config.PipelineTaskOrder))
        {
            config.PipelineTaskOrder = [.. AutomationConfig.DefaultPipelineTaskOrder];
            return true;
        }

        var order = AutomationConfig.NormalizePipelineTaskOrder(config.PipelineTaskOrder).ToList();
        if (!AutomationConfig.EnsureDailyActivityBeforeDailyMissions(order))
            return false;

        config.PipelineTaskOrder = order;
        return true;
    }

    /// <summary>MG 粉钮固定点：旧 1600,900 偏上易点飞；対戦準備需更靠右。</summary>
    private static bool MigrateMgArenaClickDefaults(AutomationConfig config)
    {
        bool changed = false;
        if (config.MgArenaChallengeClick == new ConfigPoint(1600, 900))
        {
            config.MgArenaChallengeClick = new ConfigPoint(1600, 915);
            changed = true;
        }

        if (config.MgArenaPrepareClick == new ConfigPoint(1600, 900) ||
            config.MgArenaPrepareClick == new ConfigPoint(1600, 915))
        {
            config.MgArenaPrepareClick = new ConfigPoint(1680, 920);
            changed = true;
        }

        return changed;
    }

    /// <summary>课外活动标题模板偏宽；奖励 OK 区需避开底栏粉钮。</summary>
    private static bool MigrateDailyActivityRoiDefaults(AutomationConfig config)
    {
        bool changed = false;
        if (config.DailyActivityTitleTopLeft == new ConfigPoint(840, 90) &&
            config.DailyActivityTitleSize == new ConfigSize(280, 70))
        {
            config.DailyActivityTitleTopLeft = new ConfigPoint(780, 50);
            config.DailyActivityTitleSize = new ConfigSize(360, 120);
            changed = true;
        }

        if (config.DailyActivityRewardOkTopLeft == new ConfigPoint(550, 700) &&
            config.DailyActivityRewardOkSize == new ConfigSize(820, 360))
        {
            config.DailyActivityRewardOkTopLeft = new ConfigPoint(700, 700);
            config.DailyActivityRewardOkSize = new ConfigSize(520, 360);
            changed = true;
        }

        // 旧奖励 OK ROI 偏矮，漏掉确认弹窗底部粉钮（实机约 0.25）。
        if (config.DailyActivityRewardOkTopLeft == new ConfigPoint(700, 720) &&
            config.DailyActivityRewardOkSize == new ConfigSize(520, 200))
        {
            config.DailyActivityRewardOkTopLeft = new ConfigPoint(700, 700);
            config.DailyActivityRewardOkSize = new ConfigSize(520, 360);
            changed = true;
        }

        return changed;
    }

    private static bool MigrateShopEntryDefaults(AutomationConfig config)
    {
        if (config.DailyShopExchangeHallClick != new ConfigPoint(1263, 790) ||
            config.DailyShopExchangeHallTopLeft != new ConfigPoint(1100, 700) ||
            config.DailyShopExchangeHallSize != new ConfigSize(350, 200))
            return false;

        config.DailyShopExchangeHallClick = new ConfigPoint(1540, 790);
        config.DailyShopExchangeHallTopLeft = new ConfigPoint(1200, 620);
        config.DailyShopExchangeHallSize = new ConfigSize(680, 360);
        return true;
    }

    /// <summary>
    /// 诊断根目录（相对名或绝对路径）。会剥掉误写入的 run-/task- 嵌套。
    /// </summary>
    public static string CanonicalDiagnosticDirectory(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return "diagnostics";

        string value = configured.Trim();
        if (!Path.IsPathRooted(value))
        {
            int runRel = IndexOfPathSegment(value, "run-");
            if (runRel > 0)
                value = value[..runRel].TrimEnd('\\', '/');
            return string.IsNullOrWhiteSpace(value) ? "diagnostics" : value;
        }

        string full = Path.GetFullPath(value);
        string diagToken = $"{Path.DirectorySeparatorChar}diagnostics{Path.DirectorySeparatorChar}";
        int diagIdx = full.IndexOf(diagToken, StringComparison.OrdinalIgnoreCase);
        if (diagIdx >= 0)
            return full[..(diagIdx + "diagnostics".Length + 1)];

        string diagEnd = $"{Path.DirectorySeparatorChar}diagnostics";
        if (full.EndsWith(diagEnd, StringComparison.OrdinalIgnoreCase))
            return full;

        int runIdx = full.IndexOf($"{Path.DirectorySeparatorChar}run-", StringComparison.OrdinalIgnoreCase);
        if (runIdx > 0)
            return full[..runIdx];

        return full;
    }

    /// <summary>解析为绝对诊断根目录。</summary>
    public static string ResolveDiagnosticRoot(string? configured)
    {
        string canonical = CanonicalDiagnosticDirectory(configured);
        return Path.IsPathRooted(canonical)
            ? Path.GetFullPath(canonical)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, canonical));
    }

    private static int IndexOfPathSegment(string path, string prefix)
    {
        string normalized = path.Replace('/', Path.DirectorySeparatorChar);
        string token = Path.DirectorySeparatorChar + prefix;
        int idx = normalized.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
            return idx;
        if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return 0;
        return -1;
    }

    private static bool MigrateDiagnosticDirectory(AutomationConfig config)
    {
        string canonical = CanonicalDiagnosticDirectory(config.DiagnosticDirectory);
        string preferred = canonical;
        try
        {
            string absolute = ResolveDiagnosticRoot(canonical);
            string defaultRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "diagnostics"));
            if (string.Equals(absolute, defaultRoot, StringComparison.OrdinalIgnoreCase))
                preferred = "diagnostics";
        }
        catch
        {
            /* 保持 canonical */
        }

        if (string.Equals(preferred, config.DiagnosticDirectory, StringComparison.OrdinalIgnoreCase))
            return false;
        config.DiagnosticDirectory = preferred;
        return true;
    }

    private static bool MigrateExecutionDefaults(AutomationConfig config)
    {
        bool changed = false;
        // 旧默认 F10 启动/停止 + F11 停止，迁移为“启动未设置 + F10 仅停止”。
        if (config.PauseHotkey == "F10" && config.StopHotkey == "F11")
        {
            config.PauseHotkey = "";
            config.StopHotkey = "F10";
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(config.PauseHotkey) &&
            !AutomationConfig.IsSupportedFunctionKey(config.PauseHotkey))
        {
            config.PauseHotkey = "";
            changed = true;
        }
        if (!AutomationConfig.IsSupportedFunctionKey(config.StopHotkey))
        {
            config.StopHotkey = "F10";
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(config.PauseHotkey) &&
            config.StopHotkey.Equals(config.PauseHotkey, StringComparison.OrdinalIgnoreCase))
        {
            config.PauseHotkey = "";
            changed = true;
        }
        if (config.GameLaunchTimeoutSeconds is < 5 or > 600)
        {
            config.GameLaunchTimeoutSeconds = 90;
            changed = true;
        }
        // 旧逻辑把 DMM 快捷方式拆成裸 schtasks.exe（丢了 /run /tn）；改回桌面 .lnk，仍用计划任务启动。
        if (GamePathLocator.IsSchtasksLauncher(config.GameExecutablePath) &&
            !GamePathLocator.HasSchtasksRunArguments(config.GameLaunchArguments))
        {
            string? recovered = GamePathLocator.TryRecoverLaunchPath(
                config.GameExecutablePath, config.GameLaunchArguments);
            if (!string.IsNullOrWhiteSpace(recovered) &&
                !recovered.Equals(config.GameExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                config.GameExecutablePath = recovered;
                if (GamePathLocator.IsShortcut(recovered))
                {
                    string? lnkArgs = GamePathLocator.TryResolveShortcutArguments(recovered);
                    if (GamePathLocator.HasSchtasksRunArguments(lnkArgs))
                        config.GameLaunchArguments = lnkArgs!;
                }
                changed = true;
            }
        }
        // 底栏「ショップ」购物车中心；旧点偏上/偏左会打到活动条或打不开枢纽。
        if (config.DailyShopEntryClick is { X: 1780, Y: 965 } or { X: 1810, Y: 1040 })
        {
            config.DailyShopEntryClick = new ConfigPoint(1840, 1025);
            changed = true;
        }
        // 交換所落地确认：旧 ROI 对着枢纽大图，对不上左侧「定期交換」页签。
        if (config.DailyShopExchangeHallTopLeft is { X: 1200, Y: 620 } ||
            config.DailyShopExchangeHallSize.Width > 400)
        {
            config.DailyShopExchangeHallTopLeft = new ConfigPoint(20, 140);
            config.DailyShopExchangeHallSize = new ConfigSize(300, 180);
            changed = true;
        }
        // 免费礼包标题：旧 ROI 在右下 (1200,700)，实际在左上第一格 ~ (530,300)。
        if (config.DailyFreeGiftTitleTopLeft is { X: 1200, Y: 700 } ||
            (config.DailyFreeGiftTitleSize.Width >= 650 && config.DailyFreeGiftTitleTopLeft.X >= 1000))
        {
            config.DailyFreeGiftTitleTopLeft = new ConfigPoint(300, 240);
            config.DailyFreeGiftTitleSize = new ConfigSize(500, 140);
            config.DailyFreeGiftTitleClickOffset = new ConfigPoint(0, 120);
            changed = true;
        }
        // 交換所枢纽卡片：旧点偏右打到活动条；截图日志校正到卡片中心。
        if (config.DailyShopExchangeHallClick is { X: 1540, Y: 790 } or { X: 1263, Y: 790 })
        {
            config.DailyShopExchangeHallClick = new ConfigPoint(1420, 800);
            changed = true;
        }
        // 100%OFF：贴新模板后略扩搜索区（旧 300,600/280×80 或更紧框仍可用，统一到当前默认）。
        if (config.DailyShopFreeOffTopLeft is { X: 300, Y: 600 } or { X: 348, Y: 628 } ||
            config.DailyShopFreeOffSize is { Width: 280, Height: 80 } or { Width: 140, Height: 36 })
        {
            config.DailyShopFreeOffTopLeft = new ConfigPoint(280, 580);
            config.DailyShopFreeOffSize = new ConfigSize(320, 120);
            changed = true;
        }
        // 「交換」粉钮：旧 ROI 偏下且偏窄，对不上确认弹窗右下按钮（失败日志最高约 0.12）。
        if (config.DailyShopExchangeTopLeft is { X: 1050, Y: 920 } ||
            config.DailyShopExchangeSize is { Width: 240, Height: 140 })
        {
            config.DailyShopExchangeTopLeft = new ConfigPoint(1000, 900);
            config.DailyShopExchangeSize = new ConfigSize(340, 140);
            changed = true;
        }
        // 奖励确认「OK」：旧模板/ROI 对不上弹窗底部居中粉钮（失败日志最高约 0.15）。
        if (config.DailyShopOkTopLeft is { X: 800, Y: 900 } ||
            config.DailyShopOkSize is { Width: 400, Height: 160 })
        {
            config.DailyShopOkTopLeft = new ConfigPoint(760, 900);
            config.DailyShopOkSize = new ConfigSize(420, 140);
            changed = true;
        }
        // 迷宫事件双选项：旧点 (1300,825)/(1300,700) 落在按钮外空白（1.3.7 日志卡死）。
        // 中间过渡点 (1400,610)/(1400,750) 仍偏上；按 1080p 实机按钮中心校正。
        bool eventChoiceNeedsMigrate =
            config.EventChoiceSecondOption is { X: 1300, Y: 825 } or { X: 1400, Y: 750 }
            || config.EventChoiceFirstOption is { X: 1300, Y: 700 } or { X: 1400, Y: 610 };
        if (eventChoiceNeedsMigrate)
        {
            config.EventChoiceFirstOption = new ConfigPoint(1400, 626);
            config.EventChoiceSecondOption = new ConfigPoint(1400, 768);
            changed = true;
        }
        // 每日商店金币价：旧一次 -3/-8 滑不到位；改为每次 -6、最多 10 次，并扩 ROI。
        if (config.DailyShopTicketTopLeft is { X: 200, Y: 750 } or { X: 120, Y: 680 }
            || config.DailyShopTicketSize is { Width: 500, Height: 300 } or { Width: 900, Height: 380 }
            || config.DailyShopScrollWheelNotches is -3 or -8
            || Math.Abs(config.DailyShopScrollWheelNotches) < 6
            || config.DailyShopTicketScrollAttempts < 10)
        {
            config.DailyShopTicketTopLeft = new ConfigPoint(250, 500);
            config.DailyShopTicketSize = new ConfigSize(1500, 450);
            config.DailyShopScrollWheelNotches = -6;
            config.DailyShopTicketScrollAttempts = 10;
            changed = true;
        }
        if (config.CircleShopBuyButtons is null || config.CircleShopBuyButtons.Count < CircleShopCatalog.SlotCount)
        {
            config.CircleShopBuyButtons =
            [
                new(420, 590), new(720, 590), new(1020, 590), new(1320, 590),
                new(420, 890), new(720, 890), new(1020, 890), new(1320, 890)
            ];
            changed = true;
        }
        if (config.CirclePurchases is null)
        {
            config.CirclePurchases = new CircleShopPurchases();
            changed = true;
        }
        else
            _ = config.CirclePurchases.GetSlots();
        // 每日爬塔禁止持久化完成状态；清除所有旧版本遗留标记。
        if (!string.IsNullOrWhiteSpace(config.LastDailySimulationTowerDay) ||
            !string.IsNullOrWhiteSpace(config.LastDailySimulationTowerTenRunDay) ||
            !string.IsNullOrWhiteSpace(config.LastDailySimulationTowerStableLoopDay))
        {
            config.LastDailySimulationTowerDay = null;
            config.LastDailySimulationTowerTenRunDay = null;
            config.LastDailySimulationTowerStableLoopDay = null;
            changed = true;
        }
        // 出撃準備模板已换新裁切；旧 ROI 偏小/偏上导致匹配约 0.15。
        if (config.DailySimulationPrepareTopLeft is { X: 1450, Y: 800 } or { X: 1500, Y: 900 }
            || config.DailySimulationPrepareSize is { Width: 470, Height: 170 } or { Width: 420, Height: 180 })
        {
            config.DailySimulationPrepareTopLeft = new ConfigPoint(1500, 940);
            config.DailySimulationPrepareSize = new ConfigSize(420, 140);
            changed = true;
        }
        // 塔列表 ROI：旧窄区易漏检；扩到右上排行条。
        if (config.DailySimulationListTopLeft is { X: 1600, Y: 100 }
            || config.DailySimulationListSize is { Width: 320, Height: 140 })
        {
            config.DailySimulationListTopLeft = new ConfigPoint(1400, 50);
            config.DailySimulationListSize = new ConfigSize(520, 220);
            changed = true;
        }
        // 点メイズ后「普通爬塔/通常」vs「未開拓」选择（缺省写进旧配置）。
        bool mazeNormalMissing =
            config.MazeNormalModeTopLeft is null
            || config.MazeNormalModeClick is null
            || config.MazeNormalModeSize is null
            || config.MazeNormalModeSize.Width <= 0
            || config.MazeNormalModeSize.Height <= 0;
        if (mazeNormalMissing)
        {
            config.MazeNormalModeTopLeft = new ConfigPoint(200, 200);
            config.MazeNormalModeSize = new ConfigSize(1520, 680);
            config.MazeNormalModeClick = new ConfigPoint(640, 540);
            changed = true;
        }
        if (config.DailyMissionsTabTopLeft == new ConfigPoint(0, 200) &&
            config.DailyMissionsTabSize == new ConfigSize(160, 600))
        {
            config.DailyMissionsTabTopLeft = new ConfigPoint(0, 480);
            config.DailyMissionsTabSize = new ConfigSize(160, 180);
            changed = true;
        }
        // 余矿 OK/取消：旧默认偏上，按 4K 实机截图校正到按钮中心。
        if (config.SettlementConfirmOk is { X: 1115, Y: 790 })
        {
            config.SettlementConfirmOk = new ConfigPoint(1130, 820);
            changed = true;
        }
        if (config.SettlementConfirmCancel is { X: 810, Y: 790 })
        {
            config.SettlementConfirmCancel = new ConfigPoint(809, 820);
            changed = true;
        }
        if (config.SettlementConfirmTopLeft is { X: 685, Y: 520 } &&
            config.SettlementConfirmSize is { Width: 592, Height: 424 })
        {
            config.SettlementConfirmTopLeft = new ConfigPoint(650, 500);
            config.SettlementConfirmSize = new ConfigSize(680, 450);
            changed = true;
        }
        return changed;
    }

    public static void Save(AutomationConfig config)
    {
        // 运行中 DiagnosticDirectory 可能被设为 task 子目录；落盘只保留根路径，避免嵌套污染。
        string runtime = config.DiagnosticDirectory;
        config.DiagnosticDirectory = CanonicalDiagnosticDirectory(runtime);
        try
        {
            config.Save(EnsureUserConfigPath());
        }
        finally
        {
            config.DiagnosticDirectory = runtime;
        }
    }

    /// <summary>
    /// 将旧版过大的宝物 ROI / 过低阈值迁移到当前默认，避免读到过期 AppData 配置。
    /// </summary>
    private static bool MigrateTreasureRecognitionDefaults(AutomationConfig config)
    {
        bool changed = false;

        // PowerShell ConvertTo-Json 等曾把「マブラヴ」写成字面 \uXXXX 或乱码。
        const string expectedTitle = "マブラヴ";
        if (string.IsNullOrWhiteSpace(config.WindowTitleKeyword) ||
            !config.WindowTitleKeyword.Contains('マ'))
        {
            config.WindowTitleKeyword = expectedTitle;
            changed = true;
        }

        // 旧 4K 宝物条 → 1080p 默认。
        if (config.TreasureOptionsTopLeft is { X: 956, Y: 632 } ||
            config.TreasureOptionsSize is { Width: 2162, Height: 180 } ||
            config.TreasureOptionsSize is { Width: 1440, Height: 640 } ||
            config.TreasureClickOffset is { X: -80, Y: 110 } or { X: 0, Y: 70 } or { X: -120, Y: 90 } or { X: 0, Y: 60 })
        {
            config.TreasureOptionsTopLeft = new ConfigPoint(478, 316);
            config.TreasureOptionsSize = new ConfigSize(1081, 90);
            config.TreasureClickOffset = new ConfigPoint(-40, 55);
            changed = true;
        }

        if (Math.Abs(config.TreasureMatchThreshold - 0.58) > 0.001)
        {
            config.TreasureMatchThreshold = 0.58;
            changed = true;
        }

        if (config.TreasureMatchRetryCount > 3)
        {
            config.TreasureMatchRetryCount = 3;
            changed = true;
        }

        if (config.TreasureMatchRetryDelayMs > 150)
        {
            config.TreasureMatchRetryDelayMs = 150;
            changed = true;
        }

        // 难度数字 ROI：须对齐 DigitTemplateReader（归一化 840×300 → 1080p 420×150）。
        // 旧 374×125 / 1329,326 在 1080p 上读不出；1200,340 更旧。
        if (config.DifficultyDigitTopLeft is { X: 1200, Y: 340 } or { X: 1329, Y: 326 } ||
            config.DifficultyDigitSize.Width < 400 ||
            config.DifficultyDigitSize.Height < 140)
        {
            config.DifficultyDigitTopLeft = new ConfigPoint(1320, 310);
            config.DifficultyDigitSize = new ConfigSize(420, 150);
            changed = true;
        }

        // 区域选择「選択」：旧 (1125,930) 落在粉钮上方空白，等于没点确定随后被取消。
        if (config.DifficultyConfirmClick.Y < 950 ||
            config.DifficultyConfirmClick is { X: 1125, Y: 930 })
        {
            config.DifficultyConfirmClick = new ConfigPoint(1140, 975);
            changed = true;
        }

        // 识别轮询：旧默认 120ms 偏慢；统一收到 50ms。双击过短仍抬到更稳节奏。
        if (config.DetectionPollIntervalMs != 50)
        {
            config.DetectionPollIntervalMs = 50;
            changed = true;
        }
        if (config.DoubleClickIntervalMs < 150)
        {
            config.DoubleClickIntervalMs = 180;
            changed = true;
        }

        // 默认优先级迁移：钻石 → 盾 → 剑 → 心 → 骷髅 → 鞋子（闪光殿后）。
        string[] desired = ["diamond", "shield", "sword", "heart", "skull", "shoe", "sparkle"];
        string[][] legacyDefaults =
        [
            ["diamond", "sparkle", "shield", "sword", "heart"],
            ["diamond", "skull", "sword", "sparkle", "shield", "heart"],
            ["diamond", "skull", "sword", "shield", "sparkle", "heart"],
            ["sparkle", "sword", "shield", "diamond", "heart", "skull"],
            ["diamond", "shield", "sword", "heart", "skull", "sparkle"]
        ];
        bool isLegacy = legacyDefaults.Any(legacy =>
            config.TreasurePriority.SequenceEqual(legacy, StringComparer.OrdinalIgnoreCase));
        if (isLegacy)
        {
            config.TreasurePriority = [.. desired];
            changed = true;
        }
        else
        {
            if (!config.TreasurePriority.Any(k => k.Equals("skull", StringComparison.OrdinalIgnoreCase)))
            {
                config.TreasurePriority.Add("skull");
                changed = true;
            }
            if (!config.TreasurePriority.Any(k => k.Equals("shoe", StringComparison.OrdinalIgnoreCase)))
            {
                // 插在闪光前；若无闪光则追加末尾。
                int sparkleIdx = config.TreasurePriority.FindIndex(
                    k => k.Equals("sparkle", StringComparison.OrdinalIgnoreCase));
                if (sparkleIdx >= 0)
                    config.TreasurePriority.Insert(sparkleIdx, "shoe");
                else
                    config.TreasurePriority.Add("shoe");
                changed = true;
            }
        }

        // 配置基准改为 1080p；旧 4K 坐标整表迁移。
        if (config.ReferenceWidth >= 3000 ||
            config.SearchTopLeft is { X: 2230, Y: 1836 } or { X: 2198, Y: 1804 } or { X: 1099, Y: 902 } ||
            config.FourthSearchTopLeft is { X: 3204, Y: 1854 } or { X: 3254, Y: 1856 })
        {
            ApplyFixedSearchRegions(config);
            changed = true;
        }

        // 主页「クエスト」改用文字紧裁模板；旧 POI 对枪图标过紧，跨 4K/1080p 时容易掉分。
        if (config.SearchTopLeft is { X: 1091, Y: 957 } or { X: 1122, Y: 961 } or { X: 1000, Y: 910 } ||
            config.FirstSearchSize is { Width: 126, Height: 95 } or { Width: 120, Height: 90 } or { Width: 260, Height: 150 })
        {
            config.SearchTopLeft = new ConfigPoint(1080, 950);
            config.FirstSearchSize = new ConfigSize(150, 110);
            config.QuestNavTopLeft = new ConfigPoint(1080, 950);
            config.QuestNavSize = new ConfigSize(150, 110);
            changed = true;
        }

        // 「探索準備」：粉钮中心约 y=888；旧 y≥1010 点到底栏导航。模板需覆盖 1500,820 一带。
        if (config.ThirdClick.Y >= 980 ||
            config.ThirdClick.Y < 850 ||
            config.ThirdSearchTopLeft.Y > 860 ||
            config.ThirdSearchSize.Width < 360 ||
            config.ThirdSearchSize.Height < 120)
        {
            config.ThirdSearchTopLeft = new ConfigPoint(1500, 820);
            config.ThirdSearchSize = new ConfigSize(420, 140);
            config.ThirdClick = new ConfigPoint(1723, 888);
            changed = true;
        }

        // 探索按钮 ROI：需盖住完整粉钮「探索」。
        // 旧 182×38 / 1560,910 320×120 在 1080p 只擦到上沿，匹配约 0.25。
        if (config.FourthSearchTopLeft is { X: 1560, Y: 910 } or { X: 1602, Y: 927 } ||
            config.FourthSearchSize.Width < 360 ||
            config.FourthSearchSize.Height < 130 ||
            config.FourthClick.Y < 1000)
        {
            config.FourthSearchTopLeft = new ConfigPoint(1540, 940);
            config.FourthSearchSize = new ConfigSize(380, 140);
            config.FourthClick = new ConfigPoint(1730, 1015);
            changed = true;
        }

        // 战斗 SKIP：旧 ROI 偏上只擦到钮上沿（分数 ~0.23）；下移并加大盖住完整「SKIP」。
        if (config.BattleSkipTopLeft is { X: 1760, Y: 40 } or { X: 1720, Y: 20 } or { X: 1700, Y: 50 } ||
            config.BattleSkipSize.Height < 70 ||
            config.BattleSkipSize.Width < 160 ||
            config.BattleSkipClick is { X: 1816, Y: 65 } or { X: 1825, Y: 88 })
        {
            config.BattleSkipTopLeft = new ConfigPoint(1720, 70);
            config.BattleSkipSize = new ConfigSize(180, 70);
            config.BattleSkipClick = new ConfigPoint(1805, 100);
            changed = true;
        }

        // 遗物选择标题 ROI：旧 775,34 376×82 裁掉「レ」侧，1080p 分数约 0.11。
        if (config.TreasureStateTopLeft is { X: 775, Y: 34 } ||
            config.TreasureStateSize.Width < 480 ||
            config.TreasureStateSize.Height < 100)
        {
            config.TreasureStateTopLeft = new ConfigPoint(700, 15);
            config.TreasureStateSize = new ConfigSize(520, 120);
            changed = true;
        }

        // 伙伴/助っ人「立ち去る」：旧 1633,919 183×75 偏右上，类型选择页约 0.09。
        if (config.PartnerSelectionTopLeft is { X: 1633, Y: 919 } ||
            config.PartnerSelectionSize.Width < 300 ||
            config.PartnerSelectionSize.Height < 110 ||
            config.PartnerClick is { X: 1724, Y: 956 })
        {
            config.PartnerSelectionTopLeft = new ConfigPoint(1540, 930);
            config.PartnerSelectionSize = new ConfigSize(360, 130);
            config.PartnerClick = new ConfigPoint(1655, 990);
            changed = true;
        }

        // 任务页「メイズ探索」：旧 220×59 小于新模板逻辑尺寸，且易被校准偏移扫空。
        if (config.SecondSearchTopLeft is { X: 1501, Y: 444 } ||
            config.SecondSearchSize.Width < 280 ||
            config.SecondSearchSize.Height < 90)
        {
            config.SecondSearchTopLeft = new ConfigPoint(1470, 420);
            config.SecondSearchSize = new ConfigSize(300, 100);
            changed = true;
        }

        // 主线出击钮：旧 ROI (1400,860) 偏上，匹配点易落在粉钮上方白区。
        if (config.MainQuestSortieTopLeft is { X: 1400, Y: 860 } ||
            config.MainQuestSortieTopLeft.Y < 920 ||
            config.MainQuestSortieSize.Height > 150)
        {
            config.MainQuestSortieTopLeft = new ConfigPoint(1550, 960);
            config.MainQuestSortieSize = new ConfigSize(400, 120);
            changed = true;
        }

        // 困难「難易度変更」：旧 ROI (900,20) 在屏幕顶部，实际在关卡开始钮上方。
        if (config.HardQuestDifficultyTopLeft is { X: 900, Y: 20 } ||
            config.HardQuestDifficultyTopLeft.Y < 700 ||
            config.HardQuestDifficultySize.Width > 500)
        {
            config.HardQuestDifficultyTopLeft = new ConfigPoint(1600, 780);
            config.HardQuestDifficultySize = new ConfigSize(300, 100);
            changed = true;
        }

        // 困难红底 MAIN QUEST BATTLE：旧 ROI 在顶部或 y=740 偏窄，实机横幅约 (40,700)。
        if (config.HardQuestBattleTopLeft is { X: 20, Y: 40 } or { X: 40, Y: 740 } ||
            config.HardQuestBattleTopLeft.Y < 650 ||
            config.HardQuestBattleSize.Height > 200 ||
            config.HardQuestBattleSize.Width < 450)
        {
            config.HardQuestBattleTopLeft = new ConfigPoint(40, 700);
            config.HardQuestBattleSize = new ConfigSize(500, 120);
            changed = true;
        }

        // 底栏ホーム粉：旧 ROI (30,900) 偏到屏幕左侧，扫不到真正粉钮（约 612,930）。
        if (config.HomeNavTopLeft is { X: 30, Y: 900 } ||
            config.HomeNavTopLeft.X < 400 ||
            config.HomeNavSize.Width < 180)
        {
            config.HomeNavTopLeft = new ConfigPoint(590, 910);
            config.HomeNavSize = new ConfigSize(220, 140);
            changed = true;
        }

        // 结算大类左栏：旧点击点偏上/偏边；2026-09 再标定为选中蓝心。
        if (config.SettlementCategoryDaily is { X: 70, Y: 338 } or { X: 77, Y: 304 } ||
            config.SettlementCategoryEquipment is { X: 58, Y: 456 } or { X: 78, Y: 458 } ||
            config.SettlementCategoryExcavation is { X: 96, Y: 572 } or { X: 80, Y: 586 } ||
            config.SettlementCategoryArtifactor is { X: 67, Y: 674 } or { X: 80, Y: 722 } ||
            config.SettlementCategoryProbeHalfSize.Width < 16 ||
            config.SettlementCategoryProbeHalfSize.Height < 16)
        {
            config.SettlementCategoryDaily = new ConfigPoint(101, 323);
            config.SettlementCategoryEquipment = new ConfigPoint(108, 470);
            config.SettlementCategoryExcavation = new ConfigPoint(100, 594);
            config.SettlementCategoryArtifactor = new ConfigPoint(99, 731);
            config.SettlementCategoryProbeHalfSize = new ConfigSize(24, 22);
            changed = true;
        }

        // 大类模板已收紧，搜索区随之缩小（仅迁移旧 200×160）。
        if (config.SettlementCategorySearchSize is { Width: 200, Height: 160 })
        {
            config.SettlementCategorySearchSize = new ConfigSize(180, 80);
            changed = true;
        }

        // 结算小类顶栏：旧 (416/625/840/1050,200) 偏离实机蓝心。
        if (config.SettlementSubcategoryTabs is [{ X: 416, Y: 200 }, _, _, _] or
            [{ X: 416, Y: 200 }, { X: 625, Y: 200 }, { X: 840, Y: 200 }, { X: 1050, Y: 200 }])
        {
            config.SettlementSubcategoryTabs =
            [
                new(370, 186),
                new(600, 186),
                new(830, 186),
                new(1060, 186)
            ];
            changed = true;
        }

        // LvMAX / 素材不足：对齐实机模板中心（891/1673 列；tip 中心约 962,411）。
        var defaults = new AutomationConfig();
        if (config.SettlementBuyButtons is
            [{ X: 890, Y: 355 }, { X: 1630, Y: 355 }, { X: 890, Y: 545 }, { X: 1630, Y: 545 }, { X: 890, Y: 720 }, { X: 1630, Y: 720 }] or
            [{ X: 893, Y: 354 }, { X: 1672, Y: 354 }, { X: 893, Y: 552 }, { X: 1672, Y: 552 }, { X: 893, Y: 750 }, { X: 1672, Y: 750 }])
        {
            config.SettlementBuyButtons = [.. defaults.SettlementBuyButtons];
            changed = true;
        }

        if (config.SettlementBuyButtonSearchInset is { X: 40, Y: 20 } or { X: 160, Y: 60 } ||
            config.SettlementBuyButtonSearchSize is { Width: 380, Height: 140 })
        {
            config.SettlementBuyButtonSearchInset = defaults.SettlementBuyButtonSearchInset;
            config.SettlementBuyButtonSearchSize = defaults.SettlementBuyButtonSearchSize;
            changed = true;
        }

        if (config.SettlementShopTipTopLeft is { X: 720, Y: 300 } or { X: 780, Y: 340 } ||
            config.SettlementShopTipSize is { Width: 520, Height: 200 } ||
            config.SettlementShopTipSize.Width > 480 ||
            config.SettlementShopTipSize.Height > 160)
        {
            config.SettlementShopTipTopLeft = defaults.SettlementShopTipTopLeft;
            config.SettlementShopTipSize = defaults.SettlementShopTipSize;
            changed = true;
        }

        return changed;
    }

    private static void ApplyFixedSearchRegions(AutomationConfig config)
    {
        var defaults = new AutomationConfig();
        config.ReferenceWidth = defaults.ReferenceWidth;
        config.ReferenceHeight = defaults.ReferenceHeight;
        config.SearchTopLeft = defaults.SearchTopLeft;
        config.FirstSearchSize = defaults.FirstSearchSize;
        config.HomeNavTopLeft = defaults.HomeNavTopLeft;
        config.HomeNavSize = defaults.HomeNavSize;
        config.QuestNavTopLeft = defaults.QuestNavTopLeft;
        config.QuestNavSize = defaults.QuestNavSize;
        config.SecondSearchTopLeft = defaults.SecondSearchTopLeft;
        config.SecondSearchSize = defaults.SecondSearchSize;
        config.ThirdSearchTopLeft = defaults.ThirdSearchTopLeft;
        config.ThirdSearchSize = defaults.ThirdSearchSize;
        config.FourthSearchTopLeft = defaults.FourthSearchTopLeft;
        config.FourthSearchSize = defaults.FourthSearchSize;
        config.FifthSearchTopLeft = defaults.FifthSearchTopLeft;
        config.FifthSearchSize = defaults.FifthSearchSize;
        config.PartnerSelectionTopLeft = defaults.PartnerSelectionTopLeft;
        config.PartnerSelectionSize = defaults.PartnerSelectionSize;
        config.BattleSkipTopLeft = defaults.BattleSkipTopLeft;
        config.BattleSkipSize = defaults.BattleSkipSize;
        config.EventChoiceTopLeft = defaults.EventChoiceTopLeft;
        config.EventChoiceSize = defaults.EventChoiceSize;
        config.EventChoiceSelectUpperTopLeft = defaults.EventChoiceSelectUpperTopLeft;
        config.EventChoiceSelectLowerTopLeft = defaults.EventChoiceSelectLowerTopLeft;
        config.EventChoiceSelectSize = defaults.EventChoiceSelectSize;
        config.EventChoiceSelectClickOffsetX = defaults.EventChoiceSelectClickOffsetX;
        config.EventChoiceFirstOption = defaults.EventChoiceFirstOption;
        config.EventChoiceSecondOption = defaults.EventChoiceSecondOption;
        config.EventRestTopLeft = defaults.EventRestTopLeft;
        config.EventRestSize = defaults.EventRestSize;
        config.SettlementTopLeft = defaults.SettlementTopLeft;
        config.SettlementSearchTopLeft = defaults.SettlementSearchTopLeft;
        config.SettlementSearchSize = defaults.SettlementSearchSize;
        config.SettlementCategoryDaily = defaults.SettlementCategoryDaily;
        config.SettlementCategoryEquipment = defaults.SettlementCategoryEquipment;
        config.SettlementCategoryExcavation = defaults.SettlementCategoryExcavation;
        config.SettlementCategoryArtifactor = defaults.SettlementCategoryArtifactor;
        config.SettlementCategoryProbeHalfSize = defaults.SettlementCategoryProbeHalfSize;
        config.SettlementCategorySearchSize = defaults.SettlementCategorySearchSize;
        config.SettlementSubcategoryTabs = [.. defaults.SettlementSubcategoryTabs];
        config.SettlementPurchaseCountTopLeft = defaults.SettlementPurchaseCountTopLeft;
        config.SettlementPurchaseCountSize = defaults.SettlementPurchaseCountSize;
        config.SettlementCurrencyTopLeft = defaults.SettlementCurrencyTopLeft;
        config.SettlementCurrencySize = defaults.SettlementCurrencySize;
        config.SettlementBuyButtons = [.. defaults.SettlementBuyButtons];
        config.SettlementMultiplierToggle = defaults.SettlementMultiplierToggle;
        config.SettlementMultiplierTopLeft = defaults.SettlementMultiplierTopLeft;
        config.SettlementMultiplierSize = defaults.SettlementMultiplierSize;
        config.SettlementBuyButtonSearchInset = defaults.SettlementBuyButtonSearchInset;
        config.SettlementBuyButtonSearchSize = defaults.SettlementBuyButtonSearchSize;
        config.SettlementShopTipTopLeft = defaults.SettlementShopTipTopLeft;
        config.SettlementShopTipSize = defaults.SettlementShopTipSize;
        config.SettlementConfirmTopLeft = defaults.SettlementConfirmTopLeft;
        config.SettlementConfirmSize = defaults.SettlementConfirmSize;
        config.SettlementConfirmCancel = defaults.SettlementConfirmCancel;
        config.SettlementConfirmOk = defaults.SettlementConfirmOk;
        config.SettlementConfirmOkOffset = defaults.SettlementConfirmOkOffset;
        config.SettlementConfirmCancelOffset = defaults.SettlementConfirmCancelOffset;
        config.TreasureStateTopLeft = defaults.TreasureStateTopLeft;
        config.TreasureStateSize = defaults.TreasureStateSize;
        config.TreasureOptionsTopLeft = defaults.TreasureOptionsTopLeft;
        config.TreasureOptionsSize = defaults.TreasureOptionsSize;
        config.TreasureClickOffset = defaults.TreasureClickOffset;
        config.RouteSelectionTopLeft = defaults.RouteSelectionTopLeft;
        config.RouteSelectionSize = defaults.RouteSelectionSize;
        config.RouteTreasureOptionsTopLeft = defaults.RouteTreasureOptionsTopLeft;
        config.RouteTreasureOptionsSize = defaults.RouteTreasureOptionsSize;
        config.FirstClick = defaults.FirstClick;
        config.SecondClick = defaults.SecondClick;
        config.ThirdClick = defaults.ThirdClick;
        config.FourthClick = defaults.FourthClick;
        config.FifthClick = defaults.FifthClick;
        config.PartnerClick = defaults.PartnerClick;
        config.BattleSkipClick = defaults.BattleSkipClick;
        config.RouteClick = defaults.RouteClick;
        config.DifficultyDigitTopLeft = defaults.DifficultyDigitTopLeft;
        config.DifficultyDigitSize = defaults.DifficultyDigitSize;
        config.DifficultyDecreaseClick = defaults.DifficultyDecreaseClick;
        config.DifficultyIncreaseClick = defaults.DifficultyIncreaseClick;
        config.DifficultyOpenSliderClick = defaults.DifficultyOpenSliderClick;
        config.DifficultyListTopLeft = defaults.DifficultyListTopLeft;
        config.DifficultyListSize = defaults.DifficultyListSize;
        config.DifficultyConfirmClick = defaults.DifficultyConfirmClick;
    }
}
