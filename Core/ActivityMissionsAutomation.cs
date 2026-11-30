using BetterMuv.Services;

namespace BetterMuv.Core;

/// <summary>
/// 活动任务领取：主页 → クエスト → 左侧 Event 横幅（中间立绘会换，认 EVENT 条）→
/// イベント页 →「ミッション」→ 一括受取 → 回主页。
/// 不是右侧「課外活動」。
/// </summary>
public sealed class ActivityMissionsAutomation
{
    private const int AfterOpenDelayMs = 1600;
    private const int AfterMissionOpenDelayMs = 1400;
    private const int AfterClaimDelayMs = 900;
    private const int AfterOkDelayMs = 700;
    private const int ClaimTimeoutMs = 3500;
    private const int OkTimeoutMs = 4000;
    private const double ClaimThreshold = 0.55;
    private const double OkThreshold = 0.70;
    private const double TitleThreshold = 0.70;
    private const double EntryThreshold = 0.55;
    private const double MissionEntryThreshold = 0.60;
    private const int OpenAttempts = 2;
    private const int MaxClaimRounds = 3;
    private const int MaxOkRounds = 4;

    private readonly AutomationConfig _config;
    private readonly ScreenAutomation _screen;
    private readonly Action<string> _log;
    private readonly TemplateMatcher _eventTitleMatcher;
    private readonly TemplateMatcher _questEventMatcher;
    private readonly TemplateMatcher _questEventTabMatcher;
    private readonly TemplateMatcher _eventMissionMatcher;
    private readonly TemplateMatcher _missionClaimMatcher;
    private readonly TemplateMatcher _rewardOkMatcher;
    private readonly TemplateMatcher _rewardOkMatcherAlt;

    public ActivityMissionsAutomation(AutomationConfig config, Action<string> log)
    {
        _config = config;
        _log = log;
        _screen = new ScreenAutomation(config, log);
        _eventTitleMatcher = TemplateAssets.Load("event-title.png");
        _questEventMatcher = TemplateAssets.Load("quest-event.png");
        _questEventTabMatcher = TemplateAssets.Load("quest-event-tab.png");
        _eventMissionMatcher = TemplateAssets.Load("event-mission.png");
        _missionClaimMatcher = TemplateAssets.Load("mission-claim-all.png");
        _rewardOkMatcher = TemplateAssets.Load("settlement-confirm.png");
        _rewardOkMatcherAlt = TemplateAssets.Load("daily-shop-ok.png");
    }

    public async Task<TaskRunResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        GameWindow window = _screen.FindWindow(_config.WindowTitleKeyword);
        _log($"活动任务领取：已找到窗口 {window.Title}");
        if (!await _screen.FocusAsync(window.Handle, cancellationToken))
        {
            _log("未能将游戏置于前台，请先手动点一下游戏窗口。");
            return TaskRunResult.Fail("未能将游戏置于前台");
        }

        await Task.Delay(200, cancellationToken);
        window = await _screen.EnsurePreferredClientAsync(window, cancellationToken);
        _log($"活动任务领取：客户区 {window.ClientRect.Width}×{window.ClientRect.Height}");

        bool opened = false;
        for (int attempt = 1; attempt <= OpenAttempts; attempt++)
        {
            try
            {
                window = await OpenEventAsync(window, cancellationToken);
            }
            catch (InvalidOperationException ex)
            {
                _log($"活动任务领取：进入イベント失败（{attempt}/{OpenAttempts}）— {ex.Message}");
                await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken);
                if (attempt >= OpenAttempts)
                    return TaskRunResult.Fail(ex.Message);
                continue;
            }

            await Task.Delay(AfterOpenDelayMs, cancellationToken);
            window = _screen.Refresh(window);

            if (await IsEventPageAsync(window, cancellationToken))
            {
                opened = true;
                break;
            }

            _log($"活动任务领取：第 {attempt}/{OpenAttempts} 次未确认イベント标题，回主页重试。");
            await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken);
            window = _screen.Refresh(window);
        }

        if (!opened)
        {
            await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken);
            return TaskRunResult.Fail("未打开イベント");
        }

        if (!await OpenEventMissionAsync(window, cancellationToken))
        {
            await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken);
            return TaskRunResult.Fail("未点到イベント内ミッション");
        }

        window = _screen.Refresh(window);
        (int claimed, bool claimBlocked) = await ClaimAllAsync(window, cancellationToken);
        window = _screen.Refresh(window);

        _log("活动任务领取：返回主页。");
        if (!await new HudHomeReturn(_config, _screen, _log).TryAsync(window, cancellationToken))
        {
            try
            {
                await new TaskFailureHandler(_config, _log)
                    .RecoverToHomeAsync("活动任务领取", cancellationToken);
            }
            catch (Exception ex)
            {
                _log($"活动任务领取：回主页恢复失败 — {ex.Message}");
            }
        }

        _log("活动任务领取：结束。");

        if (claimBlocked)
            return TaskRunResult.Fail("一括受取后未点到奖励 OK");

        if (claimed > 0)
        {
            _log($"活动任务领取：已领取 {claimed} 轮。");
            return TaskRunResult.Success();
        }

        _log("活动任务领取：当前无可领。");
        return TaskRunResult.Success("无可领");
    }

    /// <summary>进クエスト后点左侧 Event 横幅（不依赖会换的中间立绘）。</summary>
    private async Task<GameWindow> OpenEventAsync(GameWindow window, CancellationToken cancellationToken)
    {
        ConfigPoint click = _config.ActivityMissionsEntryClick;
        ConfigPoint tl = _config.ActivityMissionsEntryTopLeft;
        ConfigSize size = _config.ActivityMissionsEntrySize;

        TemplateProbeResult? best = null;
        foreach ((TemplateMatcher matcher, string name) in new (TemplateMatcher, string)[]
                 {
                     (_questEventTabMatcher, "EVENT标签"),
                     (_questEventMatcher, "Event横幅"),
                 })
        {
            TemplateProbeResult hit = await _screen.WaitForProbeAsync(
                window, matcher, tl, size,
                cancellationToken, timeoutMs: 1500, matchThreshold: EntryThreshold);
            if (hit.IsMatch && (best is null || hit.Score > best.Score))
            {
                best = hit;
                _log($"活动任务领取：命中{name}（{hit.Score:F3} @ {hit.Center.X:F0},{hit.Center.Y:F0}）。");
            }
        }

        if (best is not null && best.IsMatch)
            click = new ConfigPoint((int)Math.Round(best.Center.X), (int)Math.Round(best.Center.Y));
        else
            _log($"活动任务领取：Event 模板未命中，改用固定点（{click.X},{click.Y}）。");

        return await new QuestFromHomeEntry(_config, _screen, _log).RunAsync(
            window,
            click,
            "イベント",
            cancellationToken,
            targetReadyMatcher: null,
            singleClickTarget: true);
    }

    private async Task<bool> IsEventPageAsync(GameWindow window, CancellationToken cancellationToken)
    {
        TemplateProbeResult title = await _screen.WaitForProbeAsync(
            window, _eventTitleMatcher,
            _config.EventTitleTopLeft, _config.EventTitleSize,
            cancellationToken, timeoutMs: 4000, matchThreshold: TitleThreshold);
        if (title.IsMatch)
        {
            _log($"活动任务领取：已打开イベント（标题 {title.Score:F3}）。");
            return true;
        }

        _log($"活动任务领取：未识别イベント标题（最高 {title.Score:F4}）。");
        return false;
    }

    private async Task<bool> OpenEventMissionAsync(GameWindow window, CancellationToken cancellationToken)
    {
        TemplateProbeResult mission = await _screen.WaitForProbeAsync(
            window, _eventMissionMatcher,
            _config.ActivityMissionsMissionEntryTopLeft, _config.ActivityMissionsMissionEntrySize,
            cancellationToken, timeoutMs: 4000, matchThreshold: MissionEntryThreshold);
        if (mission.IsMatch)
        {
            _log($"活动任务领取：点击「ミッション」（{mission.Score:F3}）。");
            await _screen.ClickProbeAsync(window, mission, "ミッション", cancellationToken, settleDelayMs: 200);
            await Task.Delay(AfterMissionOpenDelayMs, cancellationToken);
            return true;
        }

        _log($"活动任务领取：未识别ミッション按钮（最高 {mission.Score:F4}），改用固定点。");
        await _screen.ClickAsync(
            window, _config.ActivityMissionsMissionClick, "ミッション(坐标)", cancellationToken);
        await Task.Delay(AfterMissionOpenDelayMs, cancellationToken);
        return true;
    }

    private async Task<(int Claimed, bool ClaimBlocked)> ClaimAllAsync(
        GameWindow window, CancellationToken cancellationToken)
    {
        int claimed = 0;
        for (int round = 1; round <= MaxClaimRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            window = _screen.Refresh(window);

            TemplateProbeResult claim = await _screen.WaitForProbeAsync(
                window, _missionClaimMatcher,
                _config.DailyMissionsClaimTopLeft, _config.DailyMissionsClaimSize,
                cancellationToken,
                timeoutMs: round == 1 ? ClaimTimeoutMs : 2000,
                matchThreshold: ClaimThreshold);
            if (!claim.IsMatch)
            {
                _log($"活动任务领取：第 {round} 轮无一括受取（最高 {claim.Score:F4}）。");
                break;
            }

            _log($"活动任务领取：点击「一括受取」（{claim.Score:F3}，{round}/{MaxClaimRounds}）。");
            await _screen.ClickProbeAsync(window, claim, "一括受取", cancellationToken, settleDelayMs: AfterClaimDelayMs);
            window = _screen.Refresh(window);
            if (!await DismissRewardOkAsync(window, cancellationToken))
            {
                _log("活动任务领取：点了一括受取但无奖励 OK，停止领取。");
                return (claimed, ClaimBlocked: true);
            }

            claimed++;
            window = _screen.Refresh(window);
            await Task.Delay(400, cancellationToken);
        }

        return (claimed, ClaimBlocked: false);
    }

    private async Task<bool> DismissRewardOkAsync(GameWindow window, CancellationToken cancellationToken)
    {
        for (int i = 1; i <= MaxOkRounds; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            window = _screen.Refresh(window);
            TemplateProbeResult? hit = null;
            foreach (TemplateMatcher matcher in new[] { _rewardOkMatcher, _rewardOkMatcherAlt })
            {
                TemplateProbeResult ok = await _screen.WaitForProbeAsync(
                    window, matcher,
                    _config.DailyMissionsOkTopLeft, _config.DailyMissionsOkSize,
                    cancellationToken, timeoutMs: i == 1 ? OkTimeoutMs : 1800, matchThreshold: OkThreshold);
                if (ok.IsMatch && (hit is null || ok.Score > hit.Score))
                    hit = ok;
            }

            if (hit is null || !hit.IsMatch)
            {
                if (i == 1)
                {
                    _log("活动任务领取：奖励 OK 未命中，结束本轮确认。");
                    return false;
                }

                return true;
            }

            _log($"活动任务领取：点击奖励 OK（{hit.Score:F3}，{i}/{MaxOkRounds}）。");
            await _screen.ClickProbeAsync(window, hit, "奖励OK", cancellationToken, settleDelayMs: AfterOkDelayMs);
        }

        return true;
    }
}
