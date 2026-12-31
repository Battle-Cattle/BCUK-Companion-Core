using System.Diagnostics;
using BCUKCompanion.Core.Api;
using BCUKCompanion.Core.Auth;
using BCUKCompanion.Core.Events;
using BCUKCompanion.Core.Models;
using BCUKCompanion.Core.Tokens;

namespace BCUKCompanion.Core;

/// <summary>
/// High-level entry point a companion app wires up: login (OAuth loopback
/// or manual token), then start/stop listening for live redemption events.
/// </summary>
public sealed partial class CompanionClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ITokenStore _tokenStore;
    private readonly LoopbackOAuthClient _oauthClient;

    // The request/response API calls; this class's matching public methods forward to it.
    private readonly CompanionApiClient _api;

    // Guards _eventLoopCts/_eventLoopTask. Only ever held across plain field
    // reads/writes -- never across an await or a wait on a task -- so it's
    // safe to take even when called from inside a ConnectionStateChanged or
    // RedemptionReceived handler that's running on the listen loop's own call
    // stack.
    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _eventLoopCts;
    private Task _eventLoopTask = Task.CompletedTask;

    // Serialises every token store write (and DiscardRejectedToken's compare-and-clear) so a token
    // saved by a login finishing on another thread can't be deleted by a clear meant for the
    // token it replaced. Lock order: this, then _lifecycleLock.
    private readonly object _tokenStoreLock = new();

    // The token the listen loop that's running right now connected with, or null between loops.
    // Loops never overlap, so an event the stream raises comes from the loop using this token.
    private string? _listeningToken;

    private int _logoutCount;

    /// <summary>
    /// How many times this client has discarded its token. Whatever was fetched from the bot at a
    /// lower count belongs to an earlier login, even if the user has since logged in again.
    /// </summary>
    public int LogoutCount => Volatile.Read(ref _logoutCount);

    /// <summary>
    /// Raised after this client has discarded its token, so anything showing what was fetched with it can drop
    /// that. <see cref="Logout"/> raises it on the calling thread before returning. <see cref="LogoutAsync"/> and
    /// <see cref="DiscardRejectedToken"/> raise it on a thread-pool thread, possibly after they've returned, so a
    /// slow subscriber can't hold them or the next connection up. A subscriber that throws is traced and skipped.
    /// The subscribers are captured during the logout, so unsubscribing after the call returns doesn't cancel a raise
    /// that's still pending: a handler that uses disposable state must synchronize that use with its disposal.
    /// </summary>
    public event EventHandler<EventArgs>? LoggedOut;

    /// <summary>The live event stream: subscribe to its events before calling <see cref="StartListening"/>.</summary>
    public CompanionEventStream Events { get; }

    /// <summary>
    /// Whether a companion token is saved. A token file that exists but can't be read (locked, or
    /// an unusable ACL) counts as not logged in rather than throwing, so status checks, including
    /// the tray app's startup, can't crash. <see cref="LogoutAsync"/> and
    /// <see cref="DiscardRejectedToken"/> read the token directly and still surface that error.
    /// </summary>
    public bool IsLoggedIn
    {
        get
        {
            try
            {
                return _tokenStore.Load() is not null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Raised when the background listen loop ends because
    /// <see cref="CompanionEventStream.RunAsync"/> threw an exception, as
    /// opposed to ending because <see cref="StopListening"/> (or a restart
    /// via <see cref="StartListening"/>) canceled it. Subscribe to this to
    /// observe and react to listen-loop failures instead of having them go
    /// silently unobserved.
    /// </summary>
    public event EventHandler<Exception>? ListenLoopFaulted;

    /// <summary>
    /// Test seam: lets unit tests substitute a controllable fake loop instead
    /// of the real Events.RunAsync, without standing up an HTTP server.
    /// </summary>
    internal Func<string, CancellationToken, Task>? ListenLoopOverride { get; set; }

    /// <summary>
    /// Test seam: lets tests await "the loop has fully unwound, including any
    /// ListenLoopFaulted dispatch" deterministically, without a fixed sleep.
    /// </summary>
    internal Task CurrentLoopTask
    {
        get { lock (_lifecycleLock) { return _eventLoopTask; } }
    }

    /// <summary>Creates a client for the bot at <paramref name="botHost"/>; nothing connects until a method is called.</summary>
    /// <param name="botHost">The bot's base URL; must be absolute HTTPS.</param>
    /// <param name="tokenStore">Where the companion token is saved and loaded.</param>
    /// <param name="httpClient">The client to call the bot with; when null, one is created and disposed with this instance.</param>
    /// <exception cref="ArgumentException"><paramref name="botHost"/> is not an HTTPS URL.</exception>
    public CompanionClient(Uri botHost, ITokenStore tokenStore, HttpClient? httpClient = null)
    {
        if (!botHost.IsAbsoluteUri || botHost.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("botHost must be an absolute HTTPS URL — the companion API always requires TLS.", nameof(botHost));
        }

        _tokenStore = tokenStore;
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient();
        _oauthClient = new LoopbackOAuthClient(_httpClient, botHost);
        _api = new CompanionApiClient(_httpClient, botHost, tokenStore);
        _botActions = new BotActionsApiClient(_api);
        Events = new CompanionEventStream(_httpClient, botHost);
    }

    /// <summary>
    /// Fetches the current list of Twitch channel-point custom rewards from
    /// GET /api/companion/rewards. The server does not filter out paused rewards, so
    /// callers that only want active ones should filter on <see cref="Reward.IsEnabled"/>
    /// themselves. There's no server-side caching, so avoid polling this aggressively —
    /// it's meant for app-start or occasional refreshes, not real-time updates (use
    /// <see cref="Events"/> for that).
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is every custom reward, paused ones included; empty when the bot returns none.</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status or an unparseable body.</exception>
    public Task<IReadOnlyList<Reward>> GetRewardsAsync(CancellationToken cancellationToken = default)
        => _api.GetRewardsAsync(cancellationToken);

    /// <summary>
    /// Fetches streamer activity events (follow/sub/resub/giftsub/raid — no redemptions)
    /// missed while disconnected, from GET /api/companion/events/recent. Meant for a
    /// one-off catch-up call; <see cref="Events"/> already backfills this automatically
    /// on every (re)connect, so most callers won't need to call this directly.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the recent activity events the bot returned; empty when there are none.</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status or an unparseable body.</exception>
    public Task<IReadOnlyList<CompanionActivityEvent>> GetRecentActivityEventsAsync(CancellationToken cancellationToken = default)
        => _api.GetRecentActivityEventsAsync(cancellationToken);

    /// <summary>
    /// Fetches the streamer's advanced commands from GET /api/companion/commands — e.g. to
    /// offer command names when mapping a command to actions. An empty list when the logged-in
    /// user isn't a streamer.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the streamer's advanced commands; empty when there are none or the user isn't a streamer.</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status or an unparseable body.</exception>
    public Task<IReadOnlyList<AdvancedCommand>> GetAdvancedCommandsAsync(CancellationToken cancellationToken = default)
        => _api.GetAdvancedCommandsAsync(cancellationToken);

    /// <summary>
    /// Reports whether this app ran an <see cref="AdvancedCommandEvent"/>'s actions, via
    /// POST /api/companion/commands/ack. A failure (or no acknowledgement within the bot's
    /// timeout) refunds the viewer.
    /// </summary>
    /// <param name="eventId">The event's <see cref="AdvancedCommandEvent.Id"/>.</param>
    /// <param name="ok">Whether every action succeeded.</param>
    /// <param name="error">Why not, when <paramref name="ok"/> is false.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True if the acknowledgement resolved the use; false if the bot had already resolved it (e.g. timed out).</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status or an unparseable body.</exception>
    public Task<bool> AckAdvancedCommandAsync(string eventId, bool ok, string? error = null, CancellationToken cancellationToken = default)
        => _api.AckAdvancedCommandAsync(eventId, ok, error, cancellationToken);

    /// <summary>
    /// Reports whether this app ran the actions for a <see cref="RedemptionEvent"/> sent with
    /// <see cref="RedemptionEvent.AckRequired"/>, via POST /api/companion/rewards/ack. Success
    /// completes the redemption; a failure (or no acknowledgement within the bot's timeout)
    /// cancels it and refunds the viewer.
    /// </summary>
    /// <param name="redemptionId">The event's <see cref="RedemptionEvent.Id"/>.</param>
    /// <param name="ok">Whether every action succeeded.</param>
    /// <param name="error">Why not, when <paramref name="ok"/> is false.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True if the acknowledgement resolved the redemption; false if the bot had already resolved it (e.g. timed out).</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status or an unparseable body.</exception>
    public Task<bool> AckRedemptionAsync(string redemptionId, bool ok, string? error = null, CancellationToken cancellationToken = default)
        => _api.AckRedemptionAsync(redemptionId, ok, error, cancellationToken);

    /// <summary>
    /// Tells the bot this app is still running an <see cref="AdvancedCommandEvent"/>'s actions, via
    /// POST /api/companion/commands/progress, so a long run (e.g. Delay actions) isn't refunded before
    /// <see cref="AckAdvancedCommandAsync"/> is sent. Each call restarts the bot's acknowledgement
    /// timeout, up to a cap the bot sets.
    /// </summary>
    /// <param name="eventId">The event's <see cref="AdvancedCommandEvent.Id"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True if the timeout was restarted; false if the bot is no longer waiting for this event.</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status (including 404 from a bot that predates progress pings) or an unparseable body.</exception>
    public Task<bool> ReportCommandProgressAsync(string eventId, CancellationToken cancellationToken = default)
        => _api.ReportCommandProgressAsync(eventId, cancellationToken);

    /// <summary>
    /// Tells the bot this app is still running the actions for a <see cref="RedemptionEvent"/> sent with
    /// <see cref="RedemptionEvent.AckRequired"/>, via POST /api/companion/rewards/progress — see
    /// <see cref="ReportCommandProgressAsync"/>.
    /// </summary>
    /// <param name="redemptionId">The event's <see cref="RedemptionEvent.Id"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True if the timeout was restarted; false if the bot is no longer waiting for this redemption.</returns>
    /// <exception cref="InvalidOperationException">No companion token is saved.</exception>
    /// <exception cref="CompanionAuthException">The saved token was rejected (401).</exception>
    /// <exception cref="CompanionApiException">The server returned a non-success status or an unparseable body.</exception>
    public Task<bool> ReportRedemptionProgressAsync(string redemptionId, CancellationToken cancellationToken = default)
        => _api.ReportRedemptionProgressAsync(redemptionId, cancellationToken);

    /// <summary>
    /// The app name, device and permissions <see cref="LoginWithBrowserAsync"/> asks for. Null (the
    /// default) sends none, so the bot issues a key that can only receive events.
    /// </summary>
    public CompanionLoginRequest? LoginRequest { get; set; }

    /// <summary>Test seam: the most recent background revoke of a login replaced by a new one.</summary>
    internal Task<LogoutResult> ReplacedLoginRevoke { get; private set; } = Task.FromResult(LogoutResult.NoToken);

    /// <summary>
    /// Runs the loopback OAuth login flow (Option A) and saves the resulting token. A token this
    /// replaces is then revoked on the bot in the background (best-effort), so old keys don't pile up.
    /// A login that fails or is canceled keeps the old token.
    /// </summary>
    /// <param name="openBrowser">Opens the given login URL in the user's browser.</param>
    /// <param name="cancellationToken">Cancels the login.</param>
    /// <returns>A task that completes once the issued token has been saved.</returns>
    public async Task LoginWithBrowserAsync(Func<Uri, Task> openBrowser, CancellationToken cancellationToken = default)
    {
        string token = await _oauthClient.LoginAsync(openBrowser, LoginRequest, timeout: null, cancellationToken).ConfigureAwait(false);
        string? replaced;
        lock (_tokenStoreLock)
        {
            replaced = LoadReplacedToken();
            _tokenStore.Save(token);
        }

        if (replaced is not null && replaced != token)
        {
            // Not the caller's token: the login has succeeded, so canceling it now mustn't keep the old key alive.
            ReplacedLoginRevoke = _api.RevokeTokenAsync(replaced, CancellationToken.None);
        }
    }

    /// <summary>The token about to be replaced, if it can be read.</summary>
    /// <returns>The saved token, or null when there is none or its file can't be read, which mustn't stop the new login being saved.</returns>
    private string? LoadReplacedToken()
    {
        try
        {
            return _tokenStore.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Couldn't read the login being replaced, so it isn't revoked: {0}", ex.Message);
            return null;
        }
    }

    /// <summary>Saves a token the user pasted in from the dashboard's manual-token page (Option B).</summary>
    /// <param name="token">The bearer token the user pasted; must not be blank.</param>
    public void SetManualToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Token must not be blank.", nameof(token));
        }

        lock (_tokenStoreLock)
        {
            _tokenStore.Save(token);
        }
    }

    /// <summary>
    /// Stops listening and discards the stored token, locally only: the token stays valid on the
    /// bot. Use <see cref="LogoutAsync"/> for a user logging out, so a copy of the token stops
    /// working too; this is for when the bot already rejected the token, or can't be reached.
    /// </summary>
    public void Logout()
    {
        DiscardTokenAndStop();
        RaiseLoggedOut(LoggedOut);
    }

    /// <summary>Test seam: the most recent background raise of <see cref="LoggedOut"/>, completed once its subscribers have returned.</summary>
    internal Task LoggedOutDispatch { get; private set; } = Task.CompletedTask;

    /// <summary>Test seam: queues the background raise of <see cref="LoggedOut"/>, so a test can choose when it runs.</summary>
    internal Func<Action, Task> QueueLoggedOut { get; set; } = Task.Run;

    /// <summary>Raises <see cref="LoggedOut"/> on a thread-pool thread, keeping its subscribers off the caller's path.</summary>
    private void RaiseLoggedOutInBackground()
    {
        // Read now, so a handler added for a later login can't be told of this logout.
        EventHandler<EventArgs>? subscribers = LoggedOut;
        LoggedOutDispatch = QueueLoggedOut(() => RaiseLoggedOut(subscribers));
    }

    /// <summary>Raises <see cref="LoggedOut"/>, isolating each subscriber so the others still run after one throws.</summary>
    /// <param name="subscribers">The handlers subscribed when the logout happened.</param>
    private void RaiseLoggedOut(EventHandler<EventArgs>? subscribers) =>
        SubscriberInvoker.Raise(
            subscribers, this, EventArgs.Empty, ex => System.Diagnostics.Trace.TraceError("A LoggedOut subscriber threw: {0}", ex));

    /// <summary>The part of <see cref="Logout"/> done under the token store lock; its callers raise <see cref="LoggedOut"/> once they've released it.</summary>
    private void DiscardTokenAndStop()
    {
        lock (_tokenStoreLock)
        {
            // Token first, so a failed delete leaves the app logged in and still listening
            // rather than disconnected while holding the token.
            _tokenStore.Clear();
            Interlocked.Increment(ref _logoutCount);
            StopListening();
        }
    }

    /// <summary>
    /// Discards the saved token after the bot rejected the one the listen loop connected with:
    /// call it from a <see cref="CompanionEventStream.ConnectionStateChanged"/> handler for
    /// <see cref="CompanionConnectionState.AuthenticationFailed"/>. Only that rejected token is
    /// discarded (and listening stopped): if a newer one was saved meanwhile, e.g. the user logged
    /// in again while the old loop was still connecting, it's kept and nothing is changed.
    /// </summary>
    /// <returns>True if the rejected token was discarded; false if a different token (or none) is saved now.</returns>
    /// <exception cref="IOException">The token file couldn't be read or deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The token file couldn't be read or deleted.</exception>
    public bool DiscardRejectedToken()
    {
        string? rejected;
        lock (_lifecycleLock)
        {
            rejected = _listeningToken;
        }

        // Compared and cleared under one lock, so a login saving a new token can't land in between.
        lock (_tokenStoreLock)
        {
            if (rejected is null || _tokenStore.Load() != rejected)
            {
                return false;
            }

            DiscardTokenAndStop();
        }

        RaiseLoggedOutInBackground();
        return true;
    }

    /// <summary>
    /// Logs out: discards the stored token, stops listening, then asks the bot to revoke it
    /// (POST /api/companion/token/revoke) so a copy of it stops working too. The local logout
    /// happens before this returns, so a token file that can't be read or deleted throws here
    /// rather than from the returned task. Revoking is best-effort: its failure (offline, a bot
    /// that predates the endpoint) only leaves the token valid on the bot, as <see cref="Logout"/> does.
    /// </summary>
    /// <param name="cancellationToken">Cancels the revoke request.</param>
    /// <returns>Whether there was a token, and whether the bot confirmed it no longer works.</returns>
    /// <exception cref="IOException">The token file couldn't be read or deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The token file couldn't be read or deleted.</exception>
    public Task<LogoutResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        string? token;
        lock (_tokenStoreLock)
        {
            token = _tokenStore.Load();
            DiscardTokenAndStop();
        }

        // The revoke starts first, so it's already on its way when subscribers hear of the logout.
        Task<LogoutResult> revoke = token is null
            ? Task.FromResult(LogoutResult.NoToken)
            : _api.RevokeTokenAsync(token, cancellationToken);
        RaiseLoggedOutInBackground();
        return revoke;
    }

    /// <summary>
    /// Starts (or restarts) the background SSE listen loop using the saved
    /// token. Returns immediately without blocking: the previous loop (if
    /// any) is canceled and guaranteed to fully unwind before the new loop's
    /// first connection attempt runs, so listen loops never overlap. Safe to
    /// call from inside a <see cref="CompanionEventStream.RedemptionReceived"/>
    /// or <see cref="CompanionEventStream.ConnectionStateChanged"/> handler.
    /// </summary>
    public void StartListening()
    {
        string? token = _tokenStore.Load();
        if (token is null)
        {
            throw new InvalidOperationException("No companion token saved — log in first.");
        }

        StartListeningWith(token);
    }

    /// <summary>
    /// Like <see cref="StartListening"/>, but does nothing when no token is saved, so a caller that
    /// only wants to resume a loop for a still-logged-in client (e.g. restarting after a fault)
    /// needn't check <see cref="IsLoggedIn"/> first. Unlike <see cref="IsLoggedIn"/>, a token file
    /// that can't be read throws, so the caller can report the failed restart.
    /// </summary>
    /// <returns>True if a listen loop was started; false if no token is saved.</returns>
    /// <exception cref="IOException">The token file couldn't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The token file couldn't be read.</exception>
    public bool StartListeningIfLoggedIn()
    {
        string? token = _tokenStore.Load();
        if (token is null)
        {
            return false;
        }

        StartListeningWith(token);
        return true;
    }

    /// <summary>Cancels the current listen loop (if any) and starts a new one that connects with <paramref name="token"/>.</summary>
    /// <param name="token">The saved companion token the new loop authenticates with.</param>
    private void StartListeningWith(string token)
    {
        lock (_lifecycleLock)
        {
            Task previousLoop = CancelCurrentLoopLocked();
            var cts = new CancellationTokenSource();
            _eventLoopCts = cts;
            // Task.Run forces a real async boundary so the field writes above are
            // guaranteed to be visible (and the lock released) before any loop body
            // code -- including a synchronous ConnectionStateChanged dispatch -- runs.
            // Without this, a reentrant StartListening()/StopListening() call from
            // inside that dispatch could run while this method is still on the stack.
            _eventLoopTask = Task.Run(() => RunAfterPreviousAsync(previousLoop, token, cts));
        }
    }

    /// <summary>
    /// Requests that the current listen loop stop. Only signals cancellation
    /// and returns immediately -- it never waits for the loop to finish
    /// unwinding -- so it's safe to call from inside a
    /// <see cref="CompanionEventStream.RedemptionReceived"/> or
    /// <see cref="CompanionEventStream.ConnectionStateChanged"/> handler
    /// without risking a deadlock. Subscribe to <see cref="ListenLoopFaulted"/>
    /// to observe whether the loop being stopped ended in failure.
    /// </summary>
    public void StopListening()
    {
        lock (_lifecycleLock)
        {
            CancelCurrentLoopLocked();
        }
    }

    /// <summary>Must be called while holding <see cref="_lifecycleLock"/>.</summary>
    /// <returns>The task of the loop just canceled, or a completed task when none was running.</returns>
    private Task CancelCurrentLoopLocked()
    {
        _eventLoopCts?.Cancel();
        _eventLoopCts = null;
        return _eventLoopTask;
    }

    /// <summary>Waits for the previous listen loop to unwind, then runs the next one with <paramref name="token"/> until it's canceled or fails. A failure is raised as <see cref="ListenLoopFaulted"/>.</summary>
    /// <param name="previousLoop">The previous listen loop's task, awaited (ignoring its failure) before the new loop starts.</param>
    /// <param name="token">The bearer token to connect the event stream with.</param>
    /// <param name="cts">This loop's cancellation source; disposed when the loop ends.</param>
    /// <returns>A task that completes when this loop has been canceled or has failed; it never faults.</returns>
    private async Task RunAfterPreviousAsync(Task previousLoop, string token, CancellationTokenSource cts)
    {
        try
        {
            await previousLoop.ConfigureAwait(false);
        }
        catch
        {
            // The previous loop's own failure (if any) was already surfaced
            // via ListenLoopFaulted while it was running; nothing further to
            // observe here -- we're only waiting for it to fully unwind.
        }

        lock (_lifecycleLock)
        {
            _listeningToken = token;
        }

        try
        {
            await (ListenLoopOverride ?? Events.RunAsync)(token, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Expected: StopListening() or a restart canceled this loop.
        }
        catch (Exception ex)
        {
            SubscriberInvoker.Raise(
                ListenLoopFaulted, this, ex,
                failure => Trace.TraceError("A ListenLoopFaulted subscriber threw: {0}", failure));
        }
        finally
        {
            lock (_lifecycleLock)
            {
                // If this loop exited on its own (fault or, hypothetically, a
                // clean return) rather than via StopListening()/a restart, the
                // field still points at this cts -- clear it so a later
                // StopListening() doesn't try to Cancel() what we're about to
                // dispose below.
                if (ReferenceEquals(_eventLoopCts, cts))
                {
                    _eventLoopCts = null;
                }

                // The next loop only starts once this one has unwound, so this is still its token.
                _listeningToken = null;
            }

            // Deferred until the loop has genuinely exited -- disposing eagerly in
            // CancelCurrentLoopLocked() could race with this loop still registering
            // callbacks against cts.Token (e.g. inside Task.Delay), which would throw
            // ObjectDisposedException instead of observing cancellation.
            cts.Dispose();
        }
    }

    /// <summary>Stops listening and disposes the HTTP client if this instance created it.</summary>
    public void Dispose()
    {
        StopListening();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
