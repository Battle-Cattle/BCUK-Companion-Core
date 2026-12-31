using BCUKCompanion.Core;
using BCUKCompanion.Core.Actions;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.TrayApp.Services;

/// <summary>
/// Runs each bot event (redemption, activity or advanced command) the tray app receives: a
/// balloon, the host's handlers, the event's mapped actions, and the acknowledgement the bot is
/// waiting for. Event handlers are queued on the UI thread through the delegate the tray app
/// passes in, which keeps this class free of WPF so it can be tested on its own.
/// </summary>
internal sealed class BotEventHandler
{
    private readonly CompanionTrayAppOptions _options;
    private readonly Func<Func<Task>, Task> _runOnUiThread;
    private readonly Action<string, string> _showBalloon;
    private readonly TimeProvider _timeProvider;

    private readonly DeviceEventScheduler _scheduler = new();

    /// <summary>
    /// How long resolving an event's actions and devices may take before the event is failed, so one stuck
    /// lookup can't hold up every later device event. Longer than the bot's 3-minute acknowledgement timeout:
    /// an event it has stopped waiting for is expired before then. One it is still waiting for after this long is
    /// failed too, and so refunded.
    /// </summary>
    internal static readonly TimeSpan LookupLimit = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The last lookup given up on after <see cref="LookupLimit"/>, which may still be running; completed when none
    /// has been. Lets tests wait for a late one to finish.
    /// </summary>
    internal Task AbandonedLookup { get; private set; } = Task.CompletedTask;

    /// <summary>Creates the handler for a tray app with <paramref name="options"/>; balloons go through <paramref name="showBalloon"/>.</summary>
    /// <param name="options">The host app's handlers and action dispatcher.</param>
    /// <param name="runOnUiThread">
    /// Queues work on the UI thread, in order, and returns a task for it (the tray app passes its
    /// dispatcher's <c>InvokeAsync</c>). Its tasks are never awaited: each handler catches its own errors.
    /// </param>
    /// <param name="showBalloon">Shows a tray balloon (title, text).</param>
    /// <param name="timeProvider">Times the progress pings sent while an event's actions run or wait; null for the system clock.</param>
    public BotEventHandler(
        CompanionTrayAppOptions options, Func<Func<Task>, Task> runOnUiThread, Action<string, string> showBalloon, TimeProvider? timeProvider = null)
    {
        _options = options;
        _runOnUiThread = runOnUiThread;
        _showBalloon = showBalloon;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private static readonly Dictionary<string, string> ActivityTitles = new(StringComparer.Ordinal)
    {
        ["follow"] = "New Follower",
        ["sub"] = "New Sub",
        ["resub"] = "Resub",
        ["giftsub"] = "Gift Sub",
        ["raid"] = "Raid",
    };

    /// <summary>
    /// Shows a balloon for a redemption and hands it to the host's handlers and mapped actions,
    /// then acknowledges it to the bot when its reward requires companion confirmation — a
    /// failure there cancels the redemption and refunds the viewer. While those actions run, the
    /// bot gets a progress ping every minute so long actions aren't refunded mid-run.
    /// </summary>
    /// <param name="client">The client the redemption arrived on, which its progress pings and acknowledgement go through.</param>
    /// <param name="redemption">The channel-point redemption to handle.</param>
    public void OnRedemption(CompanionClient client, RedemptionEvent redemption)
    {
        // Before queuing, so the event's bot actions are held to the login it arrived under.
        var botContext = BotContext(client);
        _ = _runOnUiThread(async () =>
        {
            _showBalloon(redemption.RewardTitle, $"Redeemed by {redemption.DisplayName}");

            var botEvent = new BotEventArgs(
                EventActionDispatcher.RedemptionEventName,
                new Dictionary<string, string?>
                {
                    ["redemptionId"] = redemption.Id,
                    ["rewardId"] = redemption.RewardId,
                    ["rewardTitle"] = redemption.RewardTitle,
                    ["userLogin"] = redemption.UserLogin,
                    ["userName"] = redemption.UserName,
                    ["userInput"] = redemption.UserInput,
                    ["redeemedAt"] = redemption.RedeemedAt.ToString("o"),
                });
            if (!redemption.NeedsAck)
            {
                await HandleBotEventAsync(botEvent, botContext).ConfigureAwait(true);
                return;
            }

            var expiry = new AckExpiry(_timeProvider);
            (bool ok, string? error) = await AckProgressPinger.RunWithProgressAsync(
                () => HandleBotEventAsync(botEvent, botContext, expiry),
                expiry.Watch(ct => client.ReportRedemptionProgressAsync(redemption.Id, ct)),
                null,
                _timeProvider).ConfigureAwait(true);
            await TrySendAckAsync(() => client.AckRedemptionAsync(redemption.Id, ok, error)).ConfigureAwait(true);
        });
    }

    /// <summary>
    /// Shows a balloon for a follow/sub/raid/... and hands it to the host's handlers. The tray
    /// app saves the activity's id only once the returned task completes (see <see cref="ActivityCheckpoint"/>).
    /// </summary>
    /// <param name="activity">The follow/sub/raid/... event to announce and hand on.</param>
    /// <returns>A task that completes once the host's handlers have finished with the activity.</returns>
    public Task OnActivity(CompanionActivityEvent activity)
    {
        return _runOnUiThread(async () =>
        {
            string title = ActivityTitles.TryGetValue(activity.Type, out string? knownTitle) ? knownTitle : activity.Type;
            string text = string.IsNullOrEmpty(activity.Detail)
                ? activity.DisplayName
                : $"{activity.DisplayName} — {activity.Detail}";
            _showBalloon(title, text);

            // Not queued behind other events' actions: activities have no mapped actions, and their
            // id isn't saved until this finishes, so waiting would only hold up the checkpoint.
            await HandleBotEventAsync(queued: false, botContext: BotContext(client: null), botEvent: new BotEventArgs(
                "activity.received",
                new Dictionary<string, string?>
                {
                    ["type"] = activity.Type,
                    ["displayName"] = activity.DisplayName,
                    ["detail"] = activity.Detail,
                    ["occurredAt"] = activity.OccurredAt.ToString("o"),
                })).ConfigureAwait(true);
        });
    }

    /// <summary>
    /// Shows a balloon for an advanced command, runs it through <see cref="HandleBotEventAsync"/>
    /// like any other event, then acknowledges it to the bot when it asks for an acknowledgement —
    /// a failure there refunds the viewer. While its actions run, the bot gets a progress ping every
    /// minute so long actions aren't refunded mid-run.
    /// </summary>
    /// <param name="client">The client the command arrived on, which its progress pings and acknowledgement go through.</param>
    /// <param name="command">The advanced command event to handle.</param>
    public void OnAdvancedCommand(CompanionClient client, AdvancedCommandEvent command)
    {
        // Before queuing, so the event's bot actions are held to the login it arrived under.
        var botContext = BotContext(client);
        _ = _runOnUiThread(async () =>
        {
            string text = command.Source == "streamdeck"
                ? "Triggered from Stream Deck"
                : $"Used by {(string.IsNullOrEmpty(command.UserName) ? command.UserLogin : command.UserName)}";
            _showBalloon(command.CommandName, text);

            BotEventArgs botEvent = BuildCommandEventArgs(command);
            if (!command.AckRequired)
            {
                await HandleBotEventAsync(botEvent, botContext).ConfigureAwait(true);
                return;
            }

            var expiry = new AckExpiry(_timeProvider);
            (bool ok, string? error) = await AckProgressPinger.RunWithProgressAsync(
                () => HandleBotEventAsync(botEvent, botContext, expiry),
                expiry.Watch(ct => client.ReportCommandProgressAsync(command.Id, ct)),
                null,
                _timeProvider).ConfigureAwait(true);
            await TrySendAckAsync(() => client.AckAdvancedCommandAsync(command.Id, ok, error)).ConfigureAwait(true);
        });
    }

    /// <summary>Ties an event's bot actions to its client, the login saved now and the app's permissions.</summary>
    /// <param name="client">The client the event came from; null when no bot actions apply.</param>
    /// <returns>The context.</returns>
    private CompanionClientActionContext BotContext(CompanionClient? client) =>
        CompanionClientActionContext.ForCurrentLogin(client, _options.Permissions);

    /// <summary>
    /// Sends an acknowledgement to the bot, ignoring a failure to reach it: the bot then refunds
    /// the viewer once its acknowledgement timeout passes, which is the right outcome when we
    /// can't say the actions ran.
    /// </summary>
    /// <param name="sendAck">Sends the acknowledgement; its result is ignored.</param>
    /// <returns>A task that completes once the acknowledgement is sent or has failed; it never faults.</returns>
    private static async Task TrySendAckAsync(Func<Task<bool>> sendAck)
    {
        try
        {
            await sendAck().ConfigureAwait(true);
        }
        catch (Exception)
        {
            // See the summary: the bot's timeout covers an acknowledgement that never arrives.
        }
    }

    /// <summary>
    /// Runs every bot event — redemption, activity or advanced command — through the same steps:
    /// the host's <see cref="CompanionTrayAppOptions.OnBotEvent"/> straight away, then its awaited
    /// <see cref="CompanionTrayAppOptions.OnBotEventAsync"/> and the event's mapped actions. Unless
    /// <paramref name="queued"/> is false, those wait while an earlier event uses a device this
    /// one's actions declare, and an event is skipped when its <paramref name="expiry"/> says the bot
    /// stopped waiting for it meanwhile, or when finding its devices took longer than <see cref="LookupLimit"/>. Returns the acknowledgement an advanced command or a
    /// confirmation-required redemption should send; the other events ignore it.
    /// </summary>
    /// <param name="botEvent">The event to hand to the host and the dispatcher.</param>
    /// <param name="botContext">What the event's bot actions use and are held to.</param>
    /// <param name="expiry">Tracks whether the bot still waits for an acknowledgement-required event; null for one that needs none.</param>
    /// <param name="queued">False to run the handlers at once without waiting for any device.</param>
    /// <returns>A task that completes with whether the event was handled successfully, and the error to report when it wasn't; it never faults.</returns>
    private Task<(bool Ok, string? Error)> HandleBotEventAsync(BotEventArgs botEvent, CompanionClientActionContext botContext, AckExpiry? expiry = null, bool queued = true)
    {
        try
        {
            _options.OnBotEvent?.Invoke(botEvent);
        }
        catch (Exception)
        {
            // Host-supplied callback — don't let it take down the shared tray process.
        }

        if (!queued)
        {
            return RunHandlersAsync(botEvent, PrepareActionsAsync(botEvent, botContext));
        }

        Task<PreparedEventDispatch?> preparing = Task.FromResult<PreparedEventDispatch?>(null);
        return _scheduler.RunAsync(
            () => DevicesOfAsync(preparing = PrepareActionsAsync(botEvent, botContext)),
            expiry,
            () => RunQueuedAsync(botEvent, preparing),
            () => SkipExpired(botEvent));
    }

    /// <summary>
    /// Runs a queued event's handlers once its turn comes. When finding its devices timed out, none are run, the
    /// host's included: with no devices reserved they could overlap other events' device work.
    /// </summary>
    /// <param name="botEvent">The event whose turn it is.</param>
    /// <param name="preparing">Resolves the event's mapped actions; completed by now.</param>
    /// <returns>A task that completes with the acknowledgement to send; it never faults.</returns>
    private Task<(bool Ok, string? Error)> RunQueuedAsync(BotEventArgs botEvent, Task<PreparedEventDispatch?> preparing) =>
        preparing.Exception?.InnerException is LookupTimedOutException timedOut
            ? Skip(botEvent, timedOut.Message)
            : RunHandlersAsync(botEvent, preparing);

    /// <summary>Builds the host's dispatcher and resolves the event's mapped actions with it.</summary>
    /// <param name="botEvent">The event whose actions to resolve.</param>
    /// <param name="botContext">What the event's bot actions use.</param>
    /// <returns>
    /// A task that completes with the actions, or null when there's no dispatcher or mappings don't apply to the event;
    /// it faults if the host's factory or the dispatcher does, or after <see cref="LookupLimit"/> without an answer.
    /// </returns>
    private async Task<PreparedEventDispatch?> PrepareActionsAsync(BotEventArgs botEvent, IEventActionContext botContext)
    {
        if (_options.CreateEventActionDispatcher is not { } createDispatcher)
        {
            return null;
        }

        // Off the UI thread: building the dispatcher typically loads the saved config.
        Task<PreparedEventDispatch?> preparing = Task.Run(() => createDispatcher().Prepare(botEvent, botContext));
        // A race rather than WaitAsync, so a TimeoutException from the preparation itself stays distinct.
        using var stopTimer = new CancellationTokenSource();
        Task limit = Task.Delay(LookupLimit, _timeProvider, stopTimer.Token);
        if (await Task.WhenAny(preparing, limit).ConfigureAwait(true) != preparing)
        {
            AbandonedLookup = preparing;
            throw new LookupTimedOutException();
        }

        stopTimer.Cancel();
        return await preparing.ConfigureAwait(true);
    }

    /// <summary>The devices the prepared actions use.</summary>
    /// <param name="preparing">Resolves the event's actions.</param>
    /// <returns>A task that completes with the device keys, empty when the actions couldn't be resolved; it never faults.</returns>
    private static async Task<IReadOnlySet<string>> DevicesOfAsync(Task<PreparedEventDispatch?> preparing)
    {
        try
        {
            return (await preparing.ConfigureAwait(true))?.Devices ?? new HashSet<string>();
        }
        catch (Exception)
        {
            // RunHandlersAsync awaits the same task and reports the failure.
            return new HashSet<string>();
        }
    }

    /// <summary>Reports an event skipped because the bot stopped waiting for it while it was queued.</summary>
    /// <param name="botEvent">The skipped event.</param>
    /// <returns>A completed task with a failed acknowledgement saying why the event didn't run.</returns>
    private Task<(bool Ok, string? Error)> SkipExpired(BotEventArgs botEvent) =>
        Skip(botEvent, "The bot stopped waiting for this event before its turn came, so its actions didn't run.");

    /// <summary>Reports an event none of whose actions are being run.</summary>
    /// <param name="botEvent">The skipped event.</param>
    /// <param name="reason">Why, for the balloon and the acknowledgement.</param>
    /// <returns>A completed task with a failed acknowledgement carrying the reason.</returns>
    private Task<(bool Ok, string? Error)> Skip(BotEventArgs botEvent, string reason)
    {
        string name = botEvent.Metadata.TryGetValue("rewardTitle", out string? title) && title is not null
            ? title
            : botEvent.Metadata.GetValueOrDefault("commandName") ?? botEvent.EventName;
        _showBalloon($"Skipped {name}", reason);
        return Task.FromResult<(bool Ok, string? Error)>((false, reason));
    }

    /// <summary>
    /// Runs the host's <see cref="CompanionTrayAppOptions.OnBotEventAsync"/>, then (when the host
    /// set <see cref="CompanionTrayAppOptions.CreateEventActionDispatcher"/>) the event's mapped
    /// actions, with a balloon for any that fail, and combines their results into one acknowledgement.
    /// </summary>
    /// <param name="botEvent">The event to hand to the host.</param>
    /// <param name="preparing">Resolves the event's mapped actions.</param>
    /// <returns>A task that completes with whether the event was handled successfully, and the error to report when it wasn't; it never faults.</returns>
    private async Task<(bool Ok, string? Error)> RunHandlersAsync(BotEventArgs botEvent, Task<PreparedEventDispatch?> preparing)
    {
        EventDispatchResult? hostResult = null;
        string? hostError = null;
        if (_options.OnBotEventAsync is { } handler)
        {
            try
            {
                hostResult = await handler(botEvent).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                hostError = ex.Message;
            }
        }

        if (_options.CreateEventActionDispatcher is null)
        {
            return hostError is null ? AdvancedCommandAck.FromDispatchResult(hostResult) : (false, hostError);
        }

        (bool Ok, string? Error) actionsAck;
        bool actionsMapped = false;
        try
        {
            PreparedEventDispatch? prepared = await preparing.ConfigureAwait(true);

            // Off the UI thread: the actions do network/BLE I/O (and Delay actions wait).
            EventDispatchResult? result = prepared is null ? null : await Task.Run(() => prepared.RunAsync()).ConfigureAwait(true);
            actionsMapped = result is { ActionResults.Count: > 0 };
            actionsAck = AdvancedCommandAck.FromDispatchResult(result);
            ReportFailedActions(result);
        }
        catch (Exception ex)
        {
            _showBalloon("Action dispatch crashed", ex.Message);
            actionsMapped = true; // A crash is a failure, never "nothing mapped".
            actionsAck = (false, ex.Message);
        }

        // With both set, the host's own handler counts too: a host that throws, or reports a
        // failed result, must not be acknowledged as a success just because the mapped actions ran.
        if (_options.OnBotEventAsync is null)
        {
            return actionsAck;
        }

        bool hostRanActions = hostResult is { ActionResults.Count: > 0 };
        (bool Ok, string? Error) hostAck = hostError is not null ? (false, hostError)
            : hostRanActions ? AdvancedCommandAck.FromDispatchResult(hostResult)
            : (true, null);

        // Nothing mapped isn't a failure when the host's own handler ran actions for the event.
        if (!actionsMapped && hostRanActions && hostError is null)
        {
            return hostAck;
        }

        return AdvancedCommandAck.Combine(hostAck, actionsAck);
    }

    /// <summary>
    /// Surfaces actions that ran but failed (a wrong device IP, an offline device, ...) as a
    /// balloon, since Debug output is compiled out of a Release build.
    /// </summary>
    /// <param name="result">The dispatch result, or null when nothing was dispatched; no balloon unless it has a failure summary.</param>
    private void ReportFailedActions(EventDispatchResult? result)
    {
        if (result?.FailureSummary is { } detail)
        {
            _showBalloon("Action failed", detail);
        }
    }

    /// <summary>
    /// The <c>command.triggered</c> event handed to the host. Each command parameter is added as
    /// <c>param.&lt;key&gt;</c>, so actions can read them from the event's metadata.
    /// </summary>
    /// <param name="command">The advanced command event the bot sent.</param>
    /// <returns>The event args, named <see cref="EventActionDispatcher.CommandEventName"/>, with the command's fields and parameters as metadata.</returns>
    private static BotEventArgs BuildCommandEventArgs(AdvancedCommandEvent command)
    {
        var metadata = new Dictionary<string, string?>
        {
            ["eventId"] = command.Id,
            ["commandId"] = command.CommandId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["commandName"] = command.CommandName,
            ["source"] = command.Source,
            ["userLogin"] = command.UserLogin,
            ["userName"] = command.UserName,
            ["args"] = command.Args,
            ["pointsSpent"] = command.PointsSpent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["triggeredAt"] = command.TriggeredAt.ToString("o"),
        };
        foreach (var (key, value) in command.Parameters ?? [])
        {
            metadata[$"param.{key}"] = value;
        }

        return new BotEventArgs(EventActionDispatcher.CommandEventName, metadata);
    }

    /// <summary>Finding an event's actions and devices took longer than <see cref="LookupLimit"/>.</summary>
    private sealed class LookupTimedOutException()
        : TimeoutException("Looking up this event's actions and devices took too long, so they weren't run.");
}
