using System.Windows;
using BetterMuv.Core;
using BetterMuv.Services;

namespace BetterMuv.Tests;

public class CaptureGeometryTests
{
    [Fact]
    public void ScaleCoefficientsComeFromDisplayOverReference()
    {
        var geometry = new CaptureGeometry(new ScreenRect(0, 0, 3840, 2160), 1920, 1080);
        Assert.Equal(2.0, geometry.ScaleX);
        Assert.Equal(2.0, geometry.ScaleY);
    }

    [Fact]
    public void ToScreenAppliesGlobalScale()
    {
        var geometry = new CaptureGeometry(new ScreenRect(0, 0, 3840, 2160), 1920, 1080);

        var first = geometry.ToScreen(new ConfigPoint(1143, 961));
        var fourth = geometry.ToScreen(new ConfigPoint(1693, 942));

        Assert.Equal(2286, first.X);
        Assert.Equal(1922, first.Y);
        Assert.Equal(3386, fourth.X);
        Assert.Equal(1884, fourth.Y);
    }

    [Fact]
    public void NonSixteenByNineViewportUsesIndependentAxesAndOrigin()
    {
        var geometry = new CaptureGeometry(new ScreenRect(12, 80, 1600, 1000), 1920, 1080);

        Point bottomRight = geometry.ToScreen(new ConfigPoint(1920, 1080));

        Assert.Equal(1612, bottomRight.X);
        Assert.Equal(1080, bottomRight.Y);
        Assert.Equal(1600 / 1920.0, geometry.ScaleX);
        Assert.Equal(1000 / 1080.0, geometry.ScaleY);
    }

    [Fact]
    public void NonSixteenByNineRegionStaysInsideViewport()
    {
        var geometry = new CaptureGeometry(new ScreenRect(12, 80, 1600, 1000), 1920, 1080);

        ScreenRect region = geometry.RegionFromTopLeftToScreen(
            new ConfigPoint(1420, 0), new ConfigSize(500, 260));

        Assert.True(region.Left >= geometry.ViewportRect.Left);
        Assert.True(region.Top >= geometry.ViewportRect.Top);
        Assert.True(region.Right <= geometry.ViewportRect.Right);
        Assert.True(region.Bottom <= geometry.ViewportRect.Bottom);
    }

    [Fact]
    public void ScaleDeltaUsesSameCoefficients()
    {
        var geometry = new CaptureGeometry(new ScreenRect(10, 20, 3840, 2160), 1920, 1080);
        Point delta = geometry.ScaleDelta(new ConfigPoint(-40, 55));
        Assert.Equal(-80, delta.X);
        Assert.Equal(110, delta.Y);
    }

    [Theory]
    [InlineData(1920, 1080, true)]
    [InlineData(3840, 2160, true)]
    [InlineData(1920, 1200, false)]
    public void AspectRatioValidationIsStrict(int width, int height, bool expected)
    {
        Assert.Equal(expected, CaptureGeometry.CheckSixteenByNine(width, height));
    }

    [Theory]
    [InlineData(1280, 720, true)]
    [InlineData(1920, 1080, true)]
    [InlineData(2560, 1440, true)]
    [InlineData(3840, 2160, true)]
    [InlineData(5760, 3240, true)]
    [InlineData(2560, 1417, false)]
    [InlineData(1920, 1040, false)]
    [InlineData(1600, 900, false)]
    public void Preferred1080LadderRecognizesCommonClients(int width, int height, bool expected)
    {
        Assert.Equal(expected, ScreenAutomation.IsPreferred1080Ladder(width, height));
    }

    [Fact]
    public void RegionFromCenterUsesGlobalScale()
    {
        var geometry = new CaptureGeometry(new ScreenRect(100, 50, 1920, 1080), 1920, 1080);

        ScreenRect result = geometry.RegionFromCenterToScreen(
            new ConfigPoint(1148, 965), new ConfigSize(250, 150));

        Assert.Equal(new ScreenRect(1123, 940, 250, 150), result);
    }

    [Fact]
    public void RegionFromTopLeftUsesGlobalScale()
    {
        var geometry = new CaptureGeometry(new ScreenRect(100, 50, 1920, 1080), 1920, 1080);

        ScreenRect result = geometry.RegionFromTopLeftToScreen(
            new ConfigPoint(1120, 922), new ConfigSize(113, 68));

        Assert.Equal(new ScreenRect(1220, 972, 113, 68), result);
    }

    [Fact]
    public void MatchCenterToScreenMapsInsideScaledRoi()
    {
        var geometry = new CaptureGeometry(new ScreenRect(0, 0, 3840, 2160), 1920, 1080);
        var search = new ScreenRect(100, 200, 400, 200);
        var match = new TemplateMatchResult(0.9, 10, 20, 40, 30);

        Point center = geometry.MatchCenterToScreen(search, match, logicalWidth: 200, logicalHeight: 100);

        Assert.Equal(100 + (10 + 20) * 400 / 200.0, center.X);
        Assert.Equal(200 + (20 + 15) * 200 / 100.0, center.Y);
    }
}

public class AutomationConfigTests
{
    [Fact]
    public void LoadMigratesLegacyMiningEntryGeometry()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                {
                  "miningEntryClick": { "x": 1462, "y": 774 },
                  "miningEntryTopLeft": { "x": 1340, "y": 650 },
                  "miningEntrySize": { "width": 260, "height": 260 }
                }
                """);

            AutomationConfig config = AutomationConfig.Load(path);

            Assert.Equal(new ConfigPoint(1420, 780), config.MiningEntryClick);
            Assert.Equal(new ConfigPoint(1280, 640), config.MiningEntryTopLeft);
            Assert.Equal(new ConfigSize(360, 360), config.MiningEntrySize);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExecutionDefaultsUseSeparatePauseAndStopHotkeys()
    {
        var config = new AutomationConfig();

        Assert.False(config.LaunchGameWithCapture);
        Assert.True(config.DailyActivityTaskEnabled);
        Assert.True(config.ActivityMissionsTaskEnabled);
        Assert.Equal(new ConfigPoint(275, 815), new AutomationConfig().ActivityMissionsEntryClick);
        Assert.Equal(new ConfigPoint(40, 620), new AutomationConfig().ActivityMissionsEntryTopLeft);
        Assert.Equal(new ConfigSize(980, 340), new AutomationConfig().ActivityMissionsEntrySize);
        Assert.Equal(new ConfigPoint(1520, 800), new AutomationConfig().ActivityMissionsHomeBannerClick);
        Assert.Equal(new ConfigPoint(1180, 920), new AutomationConfig().RosterStudentNavTopLeft);
        Assert.Equal(new ConfigPoint(380, 120), new AutomationConfig().RosterCharListTopLeft);
        Assert.Equal(new ConfigPoint(1620, 1005), new AutomationConfig().RosterItemNavClick);
        Assert.Equal(new ConfigPoint(140, 10), new AutomationConfig().EventTitleTopLeft);
        Assert.Equal(new ConfigSize(360, 120), new AutomationConfig().EventTitleSize);
        Assert.Equal(new ConfigPoint(745, 870), new AutomationConfig().ActivityMissionsMissionClick);
        Assert.Equal("", config.PauseHotkey);
        Assert.Equal("F10", config.StopHotkey);
        Assert.Equal(90, config.GameLaunchTimeoutSeconds);
        Assert.Equal(AutomationConfig.DefaultPipelineTaskOrder, AutomationConfig.NormalizePipelineTaskOrder(null));
        Assert.Equal(
            ["mainQuest", "maze", "dailyHarvest", "dailyExercises", "dailySimulationTower", "dailyShop", "dailyFreeGift", "dailyCircle", "dailyActivity", "activityMissions", "dailyFreeBoost", "dailyMgArena", "dailyMissions", "hardMainQuest"],
            AutomationConfig.NormalizePipelineTaskOrder(["mainQuest", "maze", "unknown"]));
        Assert.True(AutomationConfig.IsLegacyDefaultPipelineTaskOrder(
        [
            "maze", "mainQuest", "hardMainQuest", "dailyShop", "dailyFreeGift",
            "dailyExercises", "dailySimulationTower", "dailyActivity", "dailyMgArena", "dailyMissions",
            "dailyCircle", "dailyHarvest", "dailyFreeBoost"
        ]));
        Assert.True(AutomationConfig.IsLegacyDefaultPipelineTaskOrder(
        [
            "dailyHarvest", "dailyExercises", "dailySimulationTower", "dailyShop", "dailyFreeGift",
            "dailyCircle", "dailyFreeBoost", "dailyActivity", "dailyMgArena", "dailyMissions",
            "maze", "mainQuest", "hardMainQuest"
        ]));
        Assert.False(AutomationConfig.IsLegacyDefaultPipelineTaskOrder(AutomationConfig.DefaultPipelineTaskOrder));
        var activityAfterMissions = new List<string>
        {
            "dailyHarvest", "dailyMissions", "dailyCircle", "dailyActivity", "dailyMgArena",
            "dailyExercises", "dailySimulationTower", "dailyShop", "dailyFreeGift", "dailyFreeBoost",
            "maze", "mainQuest", "hardMainQuest"
        };
        Assert.True(AutomationConfig.EnsureDailyActivityBeforeDailyMissions(activityAfterMissions));
        Assert.True(activityAfterMissions.IndexOf("dailyActivity") < activityAfterMissions.IndexOf("dailyMissions"));
        Assert.False(AutomationConfig.EnsureDailyActivityBeforeDailyMissions(activityAfterMissions));
        Assert.Equal(new ConfigPoint(1840, 1025), new AutomationConfig().DailyShopEntryClick);
        Assert.Equal(new ConfigPoint(1420, 800), new AutomationConfig().DailyShopExchangeHallClick);
        Assert.Equal(new ConfigPoint(300, 240), new AutomationConfig().DailyFreeGiftTitleTopLeft);
        Assert.Equal(new ConfigPoint(20, 140), new AutomationConfig().DailyShopExchangeHallTopLeft);
        Assert.Equal(new ConfigSize(300, 180), new AutomationConfig().DailyShopExchangeHallSize);
        Assert.Equal(new ConfigPoint(1420, 780), new AutomationConfig().MiningEntryClick);
        Assert.Equal(new ConfigPoint(950, 550), new AutomationConfig().DailyFreeGiftShopPortalClick);
        Assert.Equal(new ConfigPoint(1611, 473), new AutomationConfig().SecondClick);
        Assert.Equal(new ConfigPoint(1080, 950), new AutomationConfig().SearchTopLeft);
        Assert.Equal(new ConfigSize(150, 110), new AutomationConfig().FirstSearchSize);
        Assert.Equal(new ConfigPoint(1470, 420), new AutomationConfig().SecondSearchTopLeft);
        Assert.Equal(new ConfigSize(300, 100), new AutomationConfig().SecondSearchSize);
        Assert.Equal(new ConfigPoint(1040, 590), new AutomationConfig().QuestBattleSimulateTopLeft);
        Assert.Equal(new ConfigSize(360, 160), new AutomationConfig().QuestBattleSimulateSize);
        Assert.Equal(new ConfigPoint(1380, 650), new AutomationConfig().QuestExercisesTopLeft);
        Assert.Equal(new ConfigSize(340, 130), new AutomationConfig().QuestExercisesSize);
        Assert.Equal(new ConfigPoint(1410, 820), new AutomationConfig().QuestActivityTopLeft);
        Assert.Equal(new ConfigSize(340, 130), new AutomationConfig().QuestActivitySize);
        Assert.Equal(new ConfigPoint(500, 635), new AutomationConfig().DailySimulationTowerClicks["fire"]);
        Assert.Equal(new ConfigPoint(1420, 635), new AutomationConfig().DailySimulationTowerClicks["water"]);
        Assert.Equal(new ConfigPoint(1420, 835), new AutomationConfig().DailySimulationTowerClicks["earth"]);
        Assert.Equal(new ConfigPoint(500, 835), new AutomationConfig().DailySimulationTowerClicks["wood"]);
        Assert.Equal(new ConfigPoint(1500, 940), new AutomationConfig().DailySimulationPrepareTopLeft);
        Assert.Equal(new ConfigSize(420, 140), new AutomationConfig().DailySimulationPrepareSize);
        Assert.Equal(new ConfigPoint(1740, 1020), new AutomationConfig().DailySimulationPrepareClick);
        Assert.Equal(new ConfigPoint(200, 200), new AutomationConfig().MazeNormalModeTopLeft);
        Assert.Equal(new ConfigSize(1520, 680), new AutomationConfig().MazeNormalModeSize);
        Assert.Equal(new ConfigPoint(640, 540), new AutomationConfig().MazeNormalModeClick);
        Assert.Equal(new ConfigPoint(100, 0), new AutomationConfig().DailySimulationTitleTopLeft);
        Assert.Equal(new ConfigSize(450, 110), new AutomationConfig().DailySimulationTitleSize);
        Assert.Equal(new ConfigPoint(1400, 50), new AutomationConfig().DailySimulationListTopLeft);
        Assert.Equal(new ConfigSize(520, 220), new AutomationConfig().DailySimulationListSize);
        Assert.Equal(new ConfigPoint(1600, 900), new AutomationConfig().DailySimulationRemainingTopLeft);
        Assert.Equal(new ConfigSize(320, 100), new AutomationConfig().DailySimulationRemainingSize);
        Assert.Equal(new ConfigPoint(0, 480), new AutomationConfig().DailyMissionsTabTopLeft);
        Assert.Equal(new ConfigSize(160, 180), new AutomationConfig().DailyMissionsTabSize);
        Assert.Equal(new ConfigPoint(70, 690), new AutomationConfig().DailyMissionsAchievementTabClick);
        Assert.Equal(new ConfigPoint(0, 0), new AutomationConfig().NavBackTopLeft);
        Assert.Equal(new ConfigSize(160, 130), new AutomationConfig().NavBackSize);
        Assert.Equal("muv_luv_girlsgardenx_cl.exe", GamePathLocator.ExecutableName);
        Assert.False(GamePathLocator.IsValid(null));
        Assert.False(GamePathLocator.IsValid(@"C:\missing\muv_luv_girlsgardenx_cl.exe"));
        Assert.False(GamePathLocator.IsValid(@"C:\missing\any.exe"));
        // DMM 快速启动：裸 schtasks 不行；带 /run /tn 可以；更推荐保存 .lnk。
        Assert.True(GamePathLocator.IsSchtasksLauncher(@"C:\Windows\System32\schtasks.exe"));
        Assert.False(GamePathLocator.IsValid(@"C:\Windows\System32\schtasks.exe"));
        Assert.True(GamePathLocator.IsValid(
            @"C:\Windows\System32\schtasks.exe",
            @"/run /tn \Microsoft\Windows\DMMGamePlayerFastLauncher\demo"));
        Assert.Null(GamePathLocator.TryNormalize(@"C:\Windows\System32\drivers\etc\hosts", out string rejectReason));
        Assert.Contains(".exe", rejectReason);
    }

    [Theory]
    [InlineData(0.9926, null, true)]
    [InlineData(0.9799, null, false)]
    [InlineData(0.9990, 1, false)]
    public void SimulationZeroStrongMatchOnlyFillsMissingOcr(
        double score, int? ocrRemaining, bool expected)
    {
        Assert.Equal(expected,
            DailySimulationTowerAutomation.IsStrongZeroMatch(score, ocrRemaining));
    }

    [Fact]
    public void RouteSelectionDefaultsUse1080pRegionsAndPriority()
    {
        var config = new AutomationConfig();

        Assert.Equal(1920, config.ReferenceWidth);
        Assert.Equal(1080, config.ReferenceHeight);
        Assert.Equal(new ConfigPoint(1500, 880), config.RouteSelectionTopLeft);
        Assert.Equal(new ConfigSize(360, 180), config.RouteSelectionSize);
        Assert.Equal(new ConfigPoint(661, 243), config.RouteTreasureOptionsTopLeft);
        Assert.Equal(new ConfigSize(209, 554), config.RouteTreasureOptionsSize);
        Assert.Equal(
            ["diamond", "shield", "sword", "heart", "skull", "shoe", "sparkle"],
            config.TreasurePriority);
        Assert.Equal("F10", config.ToggleHotkey);
        Assert.Equal("keep", config.MazeDifficultyMode);
        Assert.Equal(1, config.MazeDifficultyTarget);
        Assert.Equal(new ConfigPoint(1320, 310), config.DifficultyDigitTopLeft);
        Assert.Equal(new ConfigSize(420, 150), config.DifficultyDigitSize);
        Assert.Equal(new ConfigPoint(992, 383), config.DifficultyDecreaseClick);
        Assert.Equal(new ConfigPoint(1880, 381), config.DifficultyIncreaseClick);
        Assert.Equal(new ConfigPoint(1633, 261), config.DifficultyOpenSliderClick);
        Assert.Equal(new ConfigPoint(579, 292), config.DifficultyListTopLeft);
        Assert.Equal(new ConfigSize(182, 561), config.DifficultyListSize);
        Assert.Equal(new ConfigPoint(1140, 975), config.DifficultyConfirmClick);
    }

    [Fact]
    public void SettlementDefaultsMatchShopLayout()
    {
        var config = new AutomationConfig();

        Assert.Equal(new ConfigPoint(1674, 948), config.SettlementTopLeft);
        Assert.Equal(new ConfigPoint(1500, 880), config.SettlementSearchTopLeft);
        Assert.Equal(new ConfigSize(360, 180), config.SettlementSearchSize);
        Assert.Equal(new ConfigPoint(1610, 200), config.SettlementMultiplierToggle);
        Assert.Equal(new ConfigPoint(1640, 165), config.SettlementMultiplierTopLeft);
        Assert.Equal(new ConfigSize(140, 70), config.SettlementMultiplierSize);
        Assert.Equal(6, config.SettlementBuyButtons.Count);
        Assert.Equal(4, config.SettlementSubcategoryTabs.Count);
        Assert.False(config.SettlementPurchases.HasAnyPurchase());
        Assert.True(config.SettlementConfirmLeftover);
    }

    [Fact]
    public void PickPriorityTreasureRejectsWeakFalsePositiveDiamond()
    {
        var scored = new List<MazeAutomation.TreasureCandidate>
        {
            new("diamond", new TemplateMatchResult(0.5645, 11, 285, 60, 60)),
            new("sparkle", new TemplateMatchResult(0.4521, 544, 147, 54, 55)),
            new("shield", new TemplateMatchResult(0.8337, 11, 3, 70, 70)),
            new("sword", new TemplateMatchResult(0.8893, 21, 12, 58, 61)),
            new("heart", new TemplateMatchResult(0.4520, 544, 141, 58, 55))
        };
        string[] priority = ["diamond", "sparkle", "shield", "sword", "heart"];

        MazeAutomation.TreasureCandidate? winner =
            MazeAutomation.PickPriorityTreasure(scored, priority, threshold: 0.62);

        Assert.NotNull(winner);
        Assert.Equal("sword", winner.Key);
    }

    [Fact]
    public void PickPriorityTreasurePrefersDiamondWhenTrulyPresent()
    {
        var scored = new List<MazeAutomation.TreasureCandidate>
        {
            new("diamond", new TemplateMatchResult(0.91, 100, 10, 60, 60)),
            new("shield", new TemplateMatchResult(0.88, 400, 12, 70, 70)),
            new("sword", new TemplateMatchResult(0.85, 700, 8, 58, 61))
        };
        string[] priority = ["diamond", "sparkle", "shield", "sword", "heart"];

        MazeAutomation.TreasureCandidate? winner =
            MazeAutomation.PickPriorityTreasure(scored, priority, threshold: 0.62);

        Assert.NotNull(winner);
        Assert.Equal("diamond", winner.Key);
    }

    [Fact]
    public void TreasureOptionDefaultsUseVerticalCardRegion()
    {
        var config = new AutomationConfig();
        Assert.Equal(new ConfigPoint(700, 15), config.TreasureStateTopLeft);
        Assert.Equal(new ConfigSize(520, 120), config.TreasureStateSize);
        Assert.Equal(new ConfigPoint(478, 316), config.TreasureOptionsTopLeft);
        Assert.Equal(new ConfigSize(1081, 90), config.TreasureOptionsSize);
        Assert.Equal(0.58, config.TreasureMatchThreshold);
        Assert.Equal(new ConfigPoint(-40, 55), config.TreasureClickOffset);
    }

    [Fact]
    public void PickPriorityTreasureIgnoresWeakDiamondAgainstStrongerIcons()
    {
        var scored = new List<MazeAutomation.TreasureCandidate>
        {
            new("diamond", new TemplateMatchResult(0.6590, 800, 50, 40, 33)),
            new("shield", new TemplateMatchResult(0.8880, 1200, 40, 70, 70)),
            new("heart", new TemplateMatchResult(0.9399, 500, 56, 58, 55))
        };
        string[] priority = ["diamond", "shield", "sword", "heart", "skull", "shoe", "sparkle"];

        MazeAutomation.TreasureCandidate? winner =
            MazeAutomation.PickPriorityTreasure(scored, priority, threshold: 0.70);

        Assert.NotNull(winner);
        Assert.Equal("shield", winner.Key);
    }

    [Fact]
    public void SettlementPurchasesRoundTripThroughJson()
    {
        string path = Path.Combine(Path.GetTempPath(), $"better-muv-shop-{Guid.NewGuid():N}.json");
        try
        {
            var config = new AutomationConfig();
            config.SettlementPurchases.Daily.SkillBook1 = [-1, 0, 2, 0, 0, 1];
            config.SettlementPurchases.Equipment.Physics = [3, 0, -1, 0];
            config.SettlementPurchases.Excavation.Funds = -1;
            config.SettlementPurchases.Excavation.Training = 5;
            config.SettlementPurchases.Artifactor.Agility = [0, 1, 0, 0, -1];
            config.Save(path);

            AutomationConfig loaded = AutomationConfig.Load(path);
            Assert.Equal([-1, 0, 2, 0, 0, 1], loaded.SettlementPurchases.Daily.SkillBook1);
            Assert.Equal([3, 0, -1, 0], loaded.SettlementPurchases.Equipment.Physics);
            Assert.Equal(-1, loaded.SettlementPurchases.Excavation.Funds);
            Assert.Equal(5, loaded.SettlementPurchases.Excavation.Training);
            Assert.Equal([0, 1, 0, 0, -1], loaded.SettlementPurchases.Artifactor.Agility);
            Assert.True(loaded.SettlementPurchases.HasAnyPurchase());
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void DisableSettlementSlotReportsChangeBeforeSharedArrayIsCleared()
    {
        var purchases = new SettlementPurchases();
        int[] quantities = purchases.Equipment.Physics;
        quantities[0] = -1;

        bool changed = SettlementShopCatalog.DisableSlot(
            purchases, "equipment", "physics", 0);

        Assert.True(changed);
        Assert.Equal(0, quantities[0]);
        Assert.False(SettlementShopCatalog.DisableSlot(
            purchases, "equipment", "physics", 0));
    }

    [Fact]
    public void DisablingLimitedSlotAlsoTurnsOffPageAndCategoryBuyAll()
    {
        var purchases = new SettlementPurchases();
        SettlementShopCatalog.SetCategoryBuyAll(purchases, "equipment", true);
        Assert.True(SettlementShopCatalog.IsPageBuyAll(purchases, "equipment", "physics"));
        Assert.True(SettlementShopCatalog.IsCategoryBuyAll(purchases, "equipment"));

        Assert.True(SettlementShopCatalog.DisableSlot(
            purchases, "equipment", "physics", 0));

        Assert.False(SettlementShopCatalog.IsPageBuyAll(purchases, "equipment", "physics"));
        Assert.False(SettlementShopCatalog.IsCategoryBuyAll(purchases, "equipment"));
    }

    [Fact]
    public void DailyShopDayStartsAtFourAm()
    {
        Assert.Equal(new DateOnly(2026, 9, 3), DailyShopSchedule.CurrentShopDay(new DateTime(2026, 9, 3, 4, 0, 0)));
        Assert.Equal(new DateOnly(2026, 9, 2), DailyShopSchedule.CurrentShopDay(new DateTime(2026, 9, 3, 3, 59, 0)));
        Assert.Equal("2026-09-03", DailyShopSchedule.CurrentShopDayKey(new DateTime(2026, 9, 3, 12, 0, 0)));
        Assert.True(DailyShopSchedule.QuotaFilledThisShopDay("2026-09-03", new DateTime(2026, 9, 3, 23, 0, 0)));
        Assert.False(DailyShopSchedule.QuotaFilledThisShopDay("2026-09-03", new DateTime(2026, 9, 4, 4, 0, 0)));
        Assert.Equal(new DateTime(2026, 9, 4, 4, 0, 0), DailyShopSchedule.NextReset(new DateTime(2026, 9, 3, 12, 0, 0)));
        Assert.Equal(new DateTime(2026, 9, 3, 4, 0, 0), DailyShopSchedule.NextReset(new DateTime(2026, 9, 3, 3, 0, 0)));
    }

    [Fact]
    public void ToggleHotkeyRoundTripsThroughJson()
    {
        string path = Path.Combine(Path.GetTempPath(), $"better-muv-hotkey-{Guid.NewGuid():N}.json");
        try
        {
            var config = new AutomationConfig { ToggleHotkey = "F9" };
            config.Save(path);

            AutomationConfig loaded = AutomationConfig.Load(path);
            Assert.Equal("F9", loaded.ToggleHotkey);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void FirstRunNoticeAcceptedRoundTripsThroughJson()
    {
        string path = Path.Combine(Path.GetTempPath(), $"better-muv-firstrun-{Guid.NewGuid():N}.json");
        try
        {
            var config = new AutomationConfig { FirstRunNoticeAccepted = true };
            config.Save(path);

            AutomationConfig loaded = AutomationConfig.Load(path);
            Assert.True(loaded.FirstRunNoticeAccepted);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void IgnoredUpdateLineRoundTripsThroughJson()
    {
        string path = Path.Combine(Path.GetTempPath(), $"better-muv-ignore-line-{Guid.NewGuid():N}.json");
        try
        {
            var config = new AutomationConfig { IgnoredUpdateMajor = 1, IgnoredUpdateMinor = 3 };
            config.Save(path);

            AutomationConfig loaded = AutomationConfig.Load(path);
            Assert.Equal(1, loaded.IgnoredUpdateMajor);
            Assert.Equal(3, loaded.IgnoredUpdateMinor);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SelectedWindowRoundTripsThroughJson()
    {
        string path = Path.Combine(Path.GetTempPath(), $"better-muv-window-{Guid.NewGuid():N}.json");
        try
        {
            var config = new AutomationConfig
            {
                WindowSelectionMode = "selected",
                SelectedWindowProcessName = "chrome",
                SelectedWindowClassName = "Chrome_WidgetWin_1",
                SelectedWindowTitle = "Muv-Luv - Google Chrome"
            };
            config.Save(path);

            AutomationConfig loaded = AutomationConfig.Load(path);
            Assert.Equal("selected", loaded.WindowSelectionMode);
            Assert.Equal("chrome", loaded.SelectedWindowProcessName);
            Assert.Equal("Chrome_WidgetWin_1", loaded.SelectedWindowClassName);
            Assert.Equal("Muv-Luv - Google Chrome", loaded.SelectedWindowTitle);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Escape")]
    [InlineData("A")]
    [InlineData("")]
    public void ToggleHotkeyRejectsUnsupportedKeys(string hotkey)
    {
        var config = new AutomationConfig { ToggleHotkey = hotkey };
        string path = Path.Combine(Path.GetTempPath(), $"better-muv-hotkey-bad-{Guid.NewGuid():N}.json");
        Assert.Throws<InvalidDataException>(() => config.Save(path));
        if (File.Exists(path))
            File.Delete(path);
    }

    [Fact]
    public void RouteTreasureRegionMapsFrom1080pRectangle()
    {
        var geometry = new CaptureGeometry(new ScreenRect(0, 0, 1920, 1080), 1920, 1080);

        ScreenRect result = geometry.RegionFromTopLeftToScreen(
            new ConfigPoint(661, 243), new ConfigSize(209, 554));

        Assert.Equal(new ScreenRect(661, 243, 209, 554), result);
    }
}

public class ReleasePackagingTests
{
    [Theory]
    [InlineData("daily-shop-hub-exchange.png")]
    [InlineData("daily-shop-hub-limited.png")]
    [InlineData("daily-shop-icon.png")]
    [InlineData("mining-home-entry.png")]
    public void RequiredShopTemplatesExistInRepo(string fileName)
    {
        string path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Assets", "Templates", fileName));
        Assert.True(File.Exists(path), $"缺少模板：{path}");
    }

    [Fact]
    public void ChildSessionTypesAreAvailable()
    {
        Assert.NotNull(typeof(BetterMuv.Services.ChildSession.ChildSessionService));
        Assert.NotNull(typeof(BetterMuv.ChildSessionWindow));
        Assert.Equal(BetterMuvInstanceType.Root, AppInstance.Type);
        Assert.Contains(
            "RdpActiveXHost",
            typeof(BetterMuv.Services.ChildSession.ChildSessionService).Assembly
                .GetTypes()
                .Select(t => t.Name));
    }

    [Fact]
    public void IgnoreLineSuppressesOnlySameMinor()
    {
        var config = new AutomationConfig { IgnoredUpdateMajor = 1, IgnoredUpdateMinor = 3 };
        Assert.True(AppUpdateService.IsSuppressed(config, new AppVersion(1, 3, 9)));
        Assert.False(AppUpdateService.IsSuppressed(config, new AppVersion(1, 4, 0)));
    }
}

public class AppVersionTests
{
    [Theory]
    [InlineData("v1.3.0", 1, 3, 0)]
    [InlineData("1.3.1", 1, 3, 1)]
    [InlineData("2.0", 2, 0, 0)]
    [InlineData("1.4.2+local-20261008", 1, 4, 2)]
    [InlineData("v1.5.0-beta", 1, 5, 0)]
    public void TryParseAcceptsCommonReleaseTags(string raw, int major, int minor, int patch)
    {
        Assert.True(AppVersion.TryParse(raw, out AppVersion version));
        Assert.Equal(new AppVersion(major, minor, patch), version);
    }

    [Fact]
    public void CompareDetectsNewerPatchAndMajor()
    {
        Assert.True(new AppVersion(1, 3, 1) > new AppVersion(1, 3, 0));
        Assert.True(new AppVersion(2, 0, 0) > new AppVersion(1, 9, 9));
        Assert.False(new AppVersion(1, 3, 0) > new AppVersion(1, 3, 0));
    }

    [Fact]
    public void IsSuppressedOnlySameMinorLine()
    {
        var config = new AutomationConfig { IgnoredUpdateMajor = 1, IgnoredUpdateMinor = 3 };
        Assert.True(AppUpdateService.IsSuppressed(config, new AppVersion(1, 3, 0)));
        Assert.True(AppUpdateService.IsSuppressed(config, new AppVersion(1, 3, 9)));
        Assert.False(AppUpdateService.IsSuppressed(config, new AppVersion(1, 4, 0)));
        Assert.False(AppUpdateService.IsSuppressed(config, new AppVersion(2, 0, 0)));
        Assert.False(AppUpdateService.IsSuppressed(
            new AutomationConfig { IgnoredUpdateMajor = 1 },
            new AppVersion(1, 3, 5)));
        Assert.False(AppUpdateService.IsSuppressed(new AutomationConfig(), new AppVersion(1, 3, 5)));
    }
}

public class DigitOcrParseTests
{
    [Theory]
    [InlineData("0 / 4", 0)]
    [InlineData("12/20", 12)]
    [InlineData("日 の 購 入 回 数 : 0 /", 0)]
    [InlineData("日 の 購 入 回 数 : 12 / ・", 12)]
    [InlineData("日 の 購 入 回 数 : O /", 0)]
    [InlineData("購入回数：3／5", 3)]
    public void TryParseRatioLeftAcceptsIncompleteRightSide(string text, int expected)
    {
        Assert.Equal(expected, DigitOcrService.TryParseRatioLeft(text));
    }

    [Theory]
    [InlineData("本日の購入回数：0/4", 0)]
    [InlineData("本日の購入回数：18/24", 18)]
    [InlineData("購入回数：4／4", 4)]
    [InlineData("18/24", 18)]
    [InlineData("0 / 4", 0)]
    [InlineData("回 : 1 8 / 24", 18)]
    [InlineData("本 日 の 購 入 回 数 : 24 / 24", 24)]
    public void TryParseDailyPurchaseRemainingUsesLeftSide(string text, int expected)
    {
        Assert.Equal(expected, DigitOcrService.TryParseDailyPurchaseRemaining(text));
    }

    [Fact]
    public void TryParseDailyPurchaseRemainingRejectsTruncatedMax()
    {
        // ROI 过窄截成「18/2」时不可信。
        Assert.Null(DigitOcrService.TryParseDailyPurchaseRemaining("本日の購入回数：18/2"));
        Assert.Null(DigitOcrService.TryParseDailyPurchaseRemaining("18 /"));
        Assert.Null(DigitOcrService.TryParseDailyPurchaseRemaining("購入回数"));
    }

    [Fact]
    public void TryParseRatioLeftReturnsNullWhenNoSlashRatio()
    {
        Assert.Null(DigitOcrService.TryParseRatioLeft("購入回数"));
        Assert.Null(DigitOcrService.TryParseRatioLeft(""));
    }
}

public class TemplateMatcherTests
{
    [Fact]
    public void FindsTemplateInsideSyntheticImage()
    {
        const int sourceWidth = 24;
        const int sourceHeight = 18;
        const int templateWidth = 6;
        const int templateHeight = 5;
        byte[] source = new byte[sourceWidth * sourceHeight];
        byte[] template = new byte[templateWidth * templateHeight];
        for (int y = 0; y < templateHeight; y++)
        {
            for (int x = 0; x < templateWidth; x++)
            {
                byte value = (byte)(40 + x + y);
                template[y * templateWidth + x] = value;
                source[(y + 4) * sourceWidth + (x + 7)] = value;
            }
        }

        TemplateMatchResult match = TemplateMatcher.MatchGray(
            source, sourceWidth, sourceHeight, template, templateWidth, templateHeight);

        Assert.True(match.Score > 0.99);
        Assert.Equal(7, match.X);
        Assert.Equal(4, match.Y);
    }
}

public class DailyActivityTests
{
    [Fact]
    public void ActivityDayStartsAtFiveAm()
    {
        Assert.Equal(new DateOnly(2026, 11, 7), DailyActivityAutomation.CurrentActivityDay(new DateTime(2026, 11, 7, 5, 0, 0)));
        Assert.Equal(new DateOnly(2026, 11, 6), DailyActivityAutomation.CurrentActivityDay(new DateTime(2026, 11, 7, 4, 59, 0)));
        Assert.Equal("2026-11-07", DailyActivityAutomation.CurrentActivityDayKey(new DateTime(2026, 11, 7, 12, 0, 0)));
        Assert.True(DailyActivityAutomation.QuotaFilledThisDay("2026-11-07", new DateTime(2026, 11, 7, 23, 0, 0)));
        Assert.False(DailyActivityAutomation.QuotaFilledThisDay("2026-11-07", new DateTime(2026, 11, 8, 5, 0, 0)));
        Assert.Equal(new DateTime(2026, 11, 8, 5, 0, 0), DailyActivityAutomation.NextReset(new DateTime(2026, 11, 7, 12, 0, 0)));
        Assert.Equal(new DateTime(2026, 11, 7, 5, 0, 0), DailyActivityAutomation.NextReset(new DateTime(2026, 11, 7, 3, 0, 0)));
    }
}

public class DailySimulationTowerTests
{
    [Theory]
    [InlineData(DayOfWeek.Monday, "fire")]
    [InlineData(DayOfWeek.Tuesday, "water")]
    [InlineData(DayOfWeek.Wednesday, "wood")]
    [InlineData(DayOfWeek.Thursday, "earth")]
    [InlineData(DayOfWeek.Friday, "water,fire")]
    [InlineData(DayOfWeek.Saturday, "earth,wood")]
    [InlineData(DayOfWeek.Sunday, "fire,water,earth,wood")]
    public void WeekdaySelectsExpectedTowers(DayOfWeek day, string expected)
    {
        Assert.Equal(expected.Split(','), DailySimulationTowerAutomation.TowerKeysFor(day));
    }

    [Theory]
    [InlineData("fire", 500, 635)]
    [InlineData("water", 1420, 635)]
    [InlineData("wood", 500, 835)]
    [InlineData("earth", 1420, 835)]
    public void TowerUsesConfirmedFixedCardCenter(string key, int x, int y)
    {
        Assert.Equal(new ConfigPoint(x, y), DailySimulationTowerAutomation.TowerPointFor(key));
    }
}
