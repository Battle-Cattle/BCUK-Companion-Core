using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using BCUKCompanion.Core.Models;
using System.Linq;

namespace BCUKCompanion.Core.Events;

/// <summary>
/// Opens and maintains the persistent SSE connection to
/// GET /api/companion/events, reconnecting with backoff on transient
/// failures, and stopping when the server reports the token is no longer
/// valid (401).
/// </summary>
public sealed class CompanionEventStream
{
    private readonly HttpClient _httpClient;
    private readonly Uri _botHost;

    private static readonly HashSet<string> ActivityEventTypes =
        new(StringComparer.Ordinal) { "follow", "sub", "resub", "giftsub", "raid" };

    // High-water mark of the newest activity event id already surfaced (live or backfilled),
    // so a post-reconnect backfill from GET /api/companion/events/recent doesn't re-raise
    // ActivityReceived for events already delivered live before the drop. CompanionActivityEvent.Id
    // is the bot's streamer_event_log.id, assigned in strictly increasing insertion order, so a
    // plain high-water mark is exact -- unlike the OccurredAt-based heuristic this replaced
    // (second-precision timestamps can't tell two distinct same-second events apart).
    private long _lastActivityEventId;

    // Recently delivered advanced command event ids. Their ids are UUIDs (no ordering to keep a
    // high-water mark on), so a small bounded window guards against the same use being raised
    // twice — which would run its actions (and acknowledge) twice.
    private const int SeenCommandEventCapacity = 256;
    private readonly HashSet<string> _seenCommandEventIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenCommandEventOrder = new();

    /// <summary>
    /// Test seam: how long the stream may go without receiving anything before it's treated as
    /// dead. The server pings every 25s, so 60s means two missed pings.
    /// </summary>
    internal TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a connection must stay open before its drop resets the reconnect backoff. Longer
    /// than the server's 25s ping interval, so a server or proxy that accepts the connection and
    /// closes it straight away is retried with a growing delay rather than about once a second.
    /// </summary>
    internal TimeSpan StableConnectionTime { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Test seam: the clock <see cref="StableConnectionTime"/> is measured with.</summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>Test seam: maps the number of failed attempts in a row to the delay before the next one.</summary>
    internal Func<int, TimeSpan> ReconnectDelay { get; set; } = ReconnectBackoff.GetDelay;

    /// <summary>Raised for each channel-point redemption, once per redemption even across reconnects.</summary>
    public event EventHandler<RedemptionEvent>? RedemptionReceived;
    /// <summary>Raised for each streamer activity event (follow, sub, raid, …), including ones backfilled after a reconnect.</summary>
    public event EventHandler<CompanionActivityEvent>? ActivityReceived;
    /// <summary>Raised for each advanced command use, once per use even across reconnects.</summary>
    public event EventHandler<AdvancedCommandEvent>? AdvancedCommandReceived;
    /// <summary>Raised whenever the connection state changes.</summary>
    public event EventHandler<CompanionConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// Raised when a subscriber to one of this stream's other events throws. The stream catches
    /// the exception so one faulty subscriber can't disconnect it or stop the subscribers after
    /// it, and reports it here instead. An exception thrown by this event's own subscribers is
    /// only traced.
    /// </summary>
    public event EventHandler<Exception>? SubscriberFailed;

    /// <summary>
    /// Raised with the new value whenever <see cref="LastActivityEventId"/> advances, so a host can
    /// persist it and seed the next run with it (see <see cref="LastActivityEventId"/>). Also raised
    /// with 0 when a <see cref="BaselineOnFirstCatchUp"/> catch-up finds no activity: the baseline is
    /// taken and there is nothing to skip, so a host that saves 0 should seed the next run with
    /// <see cref="LastActivityEventId"/> = 0 rather than baseline again (which would skip whatever
    /// arrived since).
    /// </summary>
    public event EventHandler<long>? LastActivityEventIdChanged;

    /// <summary>
    /// The newest activity event id already delivered (gets or sets it). <see cref="ActivityReceived"/> is only raised
    /// for events with a higher id. The connect-time catch-up (GET /api/companion/events/recent)
    /// returns recent events whether or not this process has seen them, so a host that wants to
    /// avoid re-announcing them after a restart persists this value (via
    /// <see cref="LastActivityEventIdChanged"/>) and sets it again before listening.
    /// </summary>
    public long LastActivityEventId
    {
        get => _lastActivityEventId;
        set => _lastActivityEventId = value;
    }

    /// <summary>
    /// When true and <see cref="LastActivityEventId"/> is still 0, the first catch-up only records
    /// the newest event's id instead of raising <see cref="ActivityReceived"/> for everything the
    /// server returns. For a host with no saved <see cref="LastActivityEventId"/> (a first run), so
    /// it doesn't announce old activity. Set before listening.
    /// </summary>
    public bool BaselineOnFirstCatchUp { get; set; }

    /// <summary>Creates a stream that connects to <paramref name="botHost"/>'s event endpoints.</summary>
    /// <param name="httpClient">Used for the SSE connection and the catch-up request.</param>
    /// <param name="botHost">The bot's base URL.</param>
    public CompanionEventStream(HttpClient httpClient, Uri botHost)
    {
        _httpClient = httpClient;
        _botHost = botHost;
    }

    /// <summary>
    /// Runs the connect/read/reconnect loop until <paramref name="cancellationToken"/>
    /// is canceled, the server reports the token is invalid/revoked (401), or says it may not
    /// receive events (403 <c>missing_permission</c>).
    /// </summary>
    /// <param name="token">The companion bearer token to connect with.</param>
    /// <param name="cancellationToken">Stops the loop, closing any open connection.</param>
    /// <returns>A task that completes when the loop is canceled or the token is rejected or lacks the permission.</returns>
    public async Task RunAsync(string token, CancellationToken cancellationToken = default)
    {
        int attempt = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            Raise(ConnectionStateChanged, CompanionConnectionState.Connecting);

            (bool shouldStop, bool stayedConnected) = await ConnectOnceAsync(token, cancellationToken).ConfigureAwait(false);
            if (shouldStop)
            {
                return;
            }

            Raise(ConnectionStateChanged, CompanionConnectionState.Disconnected);

            if (stayedConnected)
            {
                attempt = 0;
            }

            try
            {
                await Task.Delay(ReconnectDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            attempt++;
        }
    }

    /// <summary>Connects once. ShouldStop is true if the caller should stop retrying (auth or permission failure).</summary>
    /// <param name="token">The companion bearer token to connect with.</param>
    /// <param name="cancellationToken">The caller's cancellation; a cancel also ends the connection.</param>
    /// <returns>A task whose result says whether to stop retrying (a 401, or a missing permission) and whether the stream stayed connected for at least <see cref="StableConnectionTime"/> before it ended, which resets the backoff.</returns>
    private async Task<(bool ShouldStop, bool StayedConnected)> ConnectOnceAsync(string token, CancellationToken cancellationToken)
    {
        var requestUri = new Uri(_botHost, "/api/companion/events");
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // 60s idle timeout: the server pings every 25s, so two missed pings
        // means the connection is dead even without a TCP-level signal.
        using var idleCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, idleCts.Token);
        ResetIdleTimer(idleCts, IdleTimeout);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token)
                .ConfigureAwait(false);
        }
        // Only genuine transient connect failures are treated as "try again": a failed DNS
        // lookup/connect/TLS handshake or a mid-request drop (HttpRequestException, possibly
        // wrapping a SocketException), the idle-timeout/HttpClient-timeout cancellation that
        // surfaces as TaskCanceledException (the `when` clause already excludes the caller's
        // own cancellationToken, so this can't be mistaken for a deliberate stop), a bare
        // SocketException that reaches here without an HttpRequestException wrapper, or an
        // IOException from the underlying connection. Anything else (a bug elsewhere in this
        // method) propagates instead of being silently swallowed and retried forever.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or IOException or TaskCanceledException or System.Net.Sockets.SocketException)
        {
            return (ShouldStop: false, StayedConnected: false);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                bool shouldStop = await ReportRefusalAsync(response, linkedCts.Token).ConfigureAwait(false);
                return (shouldStop, StayedConnected: false);
            }

            Raise(ConnectionStateChanged, CompanionConnectionState.Connected);
            ResetIdleTimer(idleCts, IdleTimeout);
            long connectedAt = TimeProvider.GetTimestamp();

            try
            {
                // The server unilaterally closes SSE connections on token revoke/reissue,
                // and SSE itself sends no backfill -- so every (re)connect, fetch activity
                // missed while disconnected before entering the live read loop. Inside this
                // try so an idle timeout that fires while it's still running reconnects (with
                // backoff) like any other dead connection, instead of escaping RunAsync.
                await FetchRecentActivityAsync(token, linkedCts.Token).ConfigureAwait(false);

                await using Stream stream = await response.Content.ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false);
                using var streamReader = new StreamReader(stream);
                var sseReader = new SseEventReader(streamReader);

                await foreach (SseEvent sseEvent in sseReader.ReadEventsAsync(
                    onActivity: () => ResetIdleTimer(idleCts, IdleTimeout),
                    cancellationToken: linkedCts.Token).ConfigureAwait(false))
                {
                    HandleEvent(sseEvent);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Idle timeout fired — fall through to reconnect.
            }
            catch (IOException)
            {
                // Connection dropped — fall through to reconnect.
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Net.Sockets.SocketException)
            {
                // Mid-stream connection reset, possibly surfaced as HttpRequestException
                // rather than IOException depending on the transport — fall through to reconnect,
                // same as the connect-phase catch above.
            }

            return (ShouldStop: false, StayedConnected: TimeProvider.GetElapsedTime(connectedAt) >= StableConnectionTime);
        }
    }

    /// <summary>Raises the connection state a refused connection calls for, if it has one of its own.</summary>
    /// <param name="response">The non-success response.</param>
    /// <param name="cancellationToken">Cancels reading the body.</param>
    /// <returns>A task whose result is true when retrying can't help: a 401, or a missing permission.</returns>
    private async Task<bool> ReportRefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        CompanionConnectionState? state = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => CompanionConnectionState.AuthenticationFailed,
            HttpStatusCode.Forbidden when await IsMissingPermissionAsync(response, cancellationToken).ConfigureAwait(false) =>
                CompanionConnectionState.PermissionMissing,
            HttpStatusCode.TooManyRequests => CompanionConnectionState.RateLimited,
            _ => null,
        };
        if (state is { } refused)
        {
            Raise(ConnectionStateChanged, refused);
        }

        return state is CompanionConnectionState.AuthenticationFailed or CompanionConnectionState.PermissionMissing;
    }

    /// <summary>Whether a refused connection says the token lacks the permission, which retrying can't change.</summary>
    /// <param name="response">The 403 response.</param>
    /// <param name="cancellationToken">Cancels reading the body.</param>
    /// <returns>A task whose result is true for <c>missing_permission</c>; false for any other body, or one that can't be read.</returns>
    private static async Task<bool> IsMissingPermissionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return JsonHelpers.TryGetString(body, "error") == Api.ApiErrors.MissingPermission;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Raises <paramref name="handler"/>, reporting a subscriber that throws through <see cref="SubscriberFailed"/> rather than letting it end the listen loop.</summary>
    /// <typeparam name="T">The event's argument type.</typeparam>
    /// <param name="handler">The event to raise.</param>
    /// <param name="args">The event's argument.</param>
    private void Raise<T>(EventHandler<T>? handler, T args) =>
        SubscriberInvoker.Raise(handler, this, args, ReportSubscriberFailure);

    /// <summary>Raises <see cref="SubscriberFailed"/> for <paramref name="failure"/>, and traces it.</summary>
    /// <param name="failure">The exception a subscriber threw.</param>
    private void ReportSubscriberFailure(Exception failure)
    {
        System.Diagnostics.Trace.TraceError("A companion event subscriber threw: {0}", failure);
        SubscriberInvoker.Raise(SubscriberFailed, this, failure, ex => System.Diagnostics.Trace.TraceError("A SubscriberFailed subscriber threw: {0}", ex));
    }

    /// <summary>Restarts the idle countdown after the stream received something, ignoring a stream already torn down.</summary>
    /// <param name="idleCts">The source canceled when the connection has been idle too long.</param>
    /// <param name="idleTimeout">How long the connection may go without receiving anything.</param>
    private static void ResetIdleTimer(CancellationTokenSource idleCts, TimeSpan idleTimeout)
    {
        try
        {
            idleCts.CancelAfter(idleTimeout);
        }
        catch (ObjectDisposedException)
        {
            // Stream already finished tearing down.
        }
    }

    /// <summary>
    /// Best-effort fetch of activity events missed while disconnected, via
    /// GET /api/companion/events/recent. Discards anything the server marked
    /// unsuccessful (<c>ok: false</c>) or that fails the same validation live
    /// events go through, then raises <see cref="ActivityReceived"/> only for
    /// records not already delivered (see <see cref="MarkSeen"/>). Errors are
    /// swallowed — this must never fail the connection attempt itself.
    /// </summary>
    /// <param name="token">The companion bearer token to authenticate with.</param>
    /// <param name="cancellationToken">Cancels the request; the only failure that isn't swallowed.</param>
    /// <returns>A task that completes once any new activity has been dispatched.</returns>
    private async Task FetchRecentActivityAsync(string token, CancellationToken cancellationToken)
    {
        var requestUri = new Uri(_botHost, "/api/companion/events/recent");
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        string body;
        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return;
            }

            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (!EventJson.TryDeserialize(body, out RecentActivityResponse? parsed) || parsed is not { Ok: true, Events: not null })
        {
            return;
        }

        List<CompanionActivityEvent> valid = parsed.Events.Where(IsValidActivity).OrderBy(e => e.Id).ToList();

        if (BaselineOnFirstCatchUp && _lastActivityEventId == 0)
        {
            // Nothing is known about what was already shown, so treat everything the server
            // returned as seen rather than announcing it. Live events after this still go through.
            BaselineOnFirstCatchUp = false;
            if (valid.Count == 0)
            {
                // Nothing to skip: tell the host the baseline is taken, so a restart before any
                // activity has been handled catches up normally instead of baselining again.
                Raise(LastActivityEventIdChanged, 0L);
            }
            else if (MarkSeen(valid[^1]))
            {
                // No activity to dispatch here, so the host only hears about the new mark.
                Raise(LastActivityEventIdChanged, valid[^1].Id);
            }

            return;
        }

        foreach (CompanionActivityEvent activity in valid)
        {
            if (MarkSeen(activity))
            {
                DispatchActivity(activity);
            }
        }
    }

    /// <summary>Routes one SSE frame to the redemption, activity or advanced-command handler by its <c>type</c>.</summary>
    /// <param name="sseEvent">The SSE frame read from the stream; its data is JSON with a <c>type</c> field.</param>
    private void HandleEvent(SseEvent sseEvent)
    {
        if (string.IsNullOrWhiteSpace(sseEvent.Data))
        {
            return;
        }

        string? type = JsonHelpers.TryGetString(sseEvent.Data, "type");
        if (type is null)
        {
            return;
        }

        if (ActivityEventTypes.Contains(type))
        {
            HandleActivityEvent(sseEvent.Data);
        }
        else if (type == "channel_points_redemption")
        {
            HandleRedemptionEvent(sseEvent.Data);
        }
        else if (type == "advanced_command")
        {
            HandleAdvancedCommandEvent(sseEvent.Data);
        }

        // Any other type is ignored for forward compatibility.
    }

    /// <summary>
    /// Parses a live activity frame and dispatches it if it's valid and newer than anything
    /// already delivered.
    /// </summary>
    /// <param name="data">The frame's JSON data.</param>
    private void HandleActivityEvent(string data)
    {
        if (!EventJson.TryDeserialize(data, out CompanionActivityEvent? activity) || !IsValidActivity(activity))
        {
            return;
        }

        // A live event can duplicate one already surfaced by the reconnect backfill --
        // the backfill request races the SSE connection, so the server can buffer this
        // same event on the wire before the backfill response comes back. Only raise it
        // if MarkSeen says it's genuinely new.
        if (MarkSeen(activity))
        {
            DispatchActivity(activity);
        }
    }

    /// <summary>
    /// Whether an activity (live or from the catch-up) has a known type, a display name, a
    /// timestamp and a positive id; anything else is dropped rather than shown.
    /// </summary>
    /// <param name="activity">The parsed activity, or null if the JSON held <c>null</c>.</param>
    /// <returns>True when the activity has every field it needs to be shown.</returns>
    private static bool IsValidActivity(CompanionActivityEvent? activity)
    {
        if (activity is null)
        {
            return false;
        }

        var hasKnownType = ActivityEventTypes.Contains(activity.Type);
        var hasDisplayName = !string.IsNullOrWhiteSpace(activity.DisplayName);
        var hasOccurredAt = activity.OccurredAt != default;
        var hasValidId = activity.Id > 0;

        return hasKnownType && hasDisplayName && hasOccurredAt && hasValidId;
    }

    /// <summary>
    /// Records <paramref name="activity"/> against the id high-water mark shared by both live
    /// and backfilled dispatch, returning whether its id is newer than any seen so far. Both
    /// <see cref="HandleActivityEvent"/> and <see cref="FetchRecentActivityAsync"/> only raise
    /// <see cref="ActivityReceived"/> when this returns true, so the same activity arriving via
    /// both paths (the backfill request races the live SSE connection) is only delivered once.
    /// </summary>
    /// <param name="activity">The activity to record.</param>
    /// <returns>True if its id is newer than the high-water mark (which now moves to it); false if it was already delivered.</returns>
    private bool MarkSeen(CompanionActivityEvent activity)
    {
        if (activity.Id <= _lastActivityEventId)
        {
            return false;
        }

        _lastActivityEventId = activity.Id;
        return true;
    }

    /// <summary>
    /// Raises <see cref="ActivityReceived"/> for a newly seen activity, then
    /// <see cref="LastActivityEventIdChanged"/>. In that order, so a host that persists the id
    /// from the second event has always been handed the activity first: if the process exits in
    /// between, the next run shows the activity again rather than skipping one never shown.
    /// </summary>
    /// <param name="activity">The newly seen activity.</param>
    private void DispatchActivity(CompanionActivityEvent activity)
    {
        Raise(ActivityReceived, activity);
        Raise(LastActivityEventIdChanged, activity.Id);
    }

    /// <summary>Parses a channel-point redemption frame and raises <see cref="RedemptionReceived"/> if it's complete.</summary>
    /// <param name="data">The frame's JSON data.</param>
    private void HandleRedemptionEvent(string data)
    {
        if (EventJson.TryDeserialize(data, out RedemptionEvent? redemption) && IsComplete(redemption))
        {
            Raise(RedemptionReceived, redemption);
        }
    }

    /// <summary>Parses an <c>advanced_command</c> frame and raises <see cref="AdvancedCommandReceived"/> once per complete, unseen event.</summary>
    /// <param name="data">The frame's JSON data.</param>
    private void HandleAdvancedCommandEvent(string data)
    {
        if (EventJson.TryDeserialize(data, out AdvancedCommandEvent? command) && IsComplete(command) && MarkCommandSeen(command.Id))
        {
            Raise(AdvancedCommandReceived, command);
        }
    }

    /// <summary>Whether an advanced command event has the fields a handler relies on (id, name, a known source, a timestamp).</summary>
    /// <param name="command">The parsed advanced command event.</param>
    /// <returns>True when the event has every required field and a source of <c>chat</c> or <c>streamdeck</c>.</returns>
    private static bool IsComplete(AdvancedCommandEvent command) =>
        !string.IsNullOrWhiteSpace(command.Id)
        && !string.IsNullOrWhiteSpace(command.CommandName)
        && command.Source is "chat" or "streamdeck"
        && command.TriggeredAt != default;

    /// <summary>Records an advanced command event id, returning false if it was already delivered.</summary>
    /// <param name="eventId">The event's <see cref="AdvancedCommandEvent.Id"/>.</param>
    /// <returns>True if the id is new (it's now remembered); false if it was already delivered.</returns>
    private bool MarkCommandSeen(string eventId)
    {
        if (!_seenCommandEventIds.Add(eventId))
        {
            return false;
        }

        _seenCommandEventOrder.Enqueue(eventId);
        if (_seenCommandEventOrder.Count > SeenCommandEventCapacity)
        {
            _seenCommandEventIds.Remove(_seenCommandEventOrder.Dequeue());
        }

        return true;
    }

    /// <summary>The response of GET /api/companion/events/recent, used to backfill missed activity on reconnect.</summary>
    private sealed class RecentActivityResponse
    {
        /// <summary>Whether the request succeeded.</summary>
        [JsonPropertyName("ok")]
        public bool Ok { get; set; }

        /// <summary>The missed activity events.</summary>
        [JsonPropertyName("events")]
        public List<CompanionActivityEvent>? Events { get; set; }
    }

    /// <summary>Whether a redemption has every field the actions rely on; incomplete ones are dropped rather than raised.</summary>
    /// <param name="redemption">The parsed redemption event.</param>
    /// <returns>True when the redemption has a timestamp and every required string field is non-blank.</returns>
    private static bool IsComplete(RedemptionEvent redemption) =>
        redemption.RedeemedAt != default
        && RequiredStringFields(redemption).All(field => !string.IsNullOrWhiteSpace(field));

    /// <summary>The string fields a redemption must have for <see cref="IsComplete(RedemptionEvent)"/>.</summary>
    /// <param name="redemption">The redemption to read the fields from.</param>
    /// <returns>The type, reward id, reward title, user login and user name, in that order.</returns>
    private static IEnumerable<string> RequiredStringFields(RedemptionEvent redemption)
    {
        yield return redemption.Type;
        yield return redemption.RewardId;
        yield return redemption.RewardTitle;
        yield return redemption.UserLogin;
        yield return redemption.UserName;
    }
}
