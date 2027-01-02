using System.Diagnostics;
using BCUKCompanion.Core.Api;
using BCUKCompanion.Core.Events;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.Core;

/// <summary>
/// Asking the bot to do things. Every method here needs a permission on the login (see
/// <see cref="ApiPermissions"/>), and throws:
/// <list type="bullet">
/// <item><see cref="InvalidOperationException"/>: no token is saved.</item>
/// <item><see cref="CompanionPermissionException"/>: the login lacks the permission.</item>
/// <item><see cref="CompanionServerApprovalException"/>: no server, or not the one targeted, has approved the user.</item>
/// <item><see cref="CompanionKeyExpiredException"/> or <see cref="CompanionAuthException"/>: the key expired or was
/// revoked. The token is discarded first, and <see cref="LoginRejected"/> raised.</item>
/// <item><see cref="CompanionApiException"/>: any other refusal, e.g. the bot isn't in a voice channel.</item>
/// </list>
/// </summary>
public sealed partial class CompanionClient
{
    private readonly BotActionsApiClient _botActions;

    // Shared with a client that replaces this one for the same bot, so a join answered late still counts.
    private VoiceMemory _voice = new();

    // The login the running bot action was started with; calls made under another one are refused.
    private readonly AsyncLocal<RequiredLogin?> _requiredLogin = new();

    /// <summary>
    /// The server <see cref="Actions.LeaveVoiceAction"/> leaves: the one <see cref="Actions.JoinVoiceAction"/> last
    /// joined with the saved login. Null when there isn't one.
    /// </summary>
    internal JoinedServer? LastJoinedServer =>
        Volatile.Read(ref _voice.Joined) is { } joined && joined.Token == CurrentToken() ? joined : null;

    /// <summary>Records a server joined, unless the login that joined it has since been replaced.</summary>
    /// <param name="guildId">The server joined.</param>
    /// <param name="token">The token of the login that joined it.</param>
    internal void RememberJoin(string guildId, string? token)
    {
        lock (_tokenStoreLock)
        {
            if (token is not null && _tokenStore.Load() == token)
            {
                _voice.Joined = new JoinedServer(guildId, token);
            }
        }
    }

    /// <summary>Forgets a server once left, unless it has been joined again meanwhile.</summary>
    /// <param name="left">What <see cref="LastJoinedServer"/> returned before leaving.</param>
    internal void ForgetJoin(JoinedServer left) => Interlocked.CompareExchange(ref _voice.Joined, null, left);

    /// <summary>
    /// Call on a client that replaces another for the same bot, so <see cref="Actions.LeaveVoiceAction"/> still leaves
    /// the server joined through the replaced one. Does nothing when <paramref name="replaced"/> is for a different
    /// scheme, host or port; a server joined with another login is still never used. Call it before using this client:
    /// the two then also save tokens one at a time.
    /// </summary>
    /// <param name="replaced">The client this one takes over from.</param>
    public void KeepJoinedVoiceServer(CompanionClient replaced)
    {
        if (Uri.Compare(_botHost, replaced._botHost, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
        {
            // With one lock, a late join can't check the login, then record over a newer login's join.
            _tokenStoreLock = replaced._tokenStoreLock;
            _voice = replaced._voice;
        }
    }

    /// <summary>The saved token, or null when there's none.</summary>
    /// <returns>The token.</returns>
    internal string? CurrentToken()
    {
        lock (_tokenStoreLock)
        {
            return _tokenStore.Load();
        }
    }

    /// <summary>
    /// Refuses the calls the rest of the calling async method makes unless this is still the saved login, checked as
    /// each request's token is read. A login already required by a caller stays the one required.
    /// </summary>
    /// <param name="token">The login's token; null when there was none.</param>
    internal void RequireLogin(string? token) => _requiredLogin.Value ??= new RequiredLogin(token);

    /// <summary>
    /// Raised on a thread-pool thread after one of these calls found the login expired or revoked
    /// and discarded it, so the user can be asked to log in again. The event stream reports its own
    /// rejections through <see cref="CompanionEventStream.ConnectionStateChanged"/> instead.
    /// </summary>
    public event EventHandler<CompanionAuthException>? LoginRejected;

    /// <summary>
    /// Raised on a thread-pool thread when one of these calls found the login expired or revoked but
    /// couldn't discard it, with why. <see cref="IsLoggedIn"/> may still be true, so tell the user and
    /// offer a new login. <see cref="LoginRejected"/> is raised too.
    /// </summary>
    public event EventHandler<RejectedLoginNotDiscardedEventArgs>? RejectedLoginNotDiscarded;

    /// <summary>What the saved login is and can do (GET /api/key). Any valid key may ask.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the key's permissions, expiry and server approvals.</returns>
    public Task<ApiKeyInfo> GetApiKeyAsync(CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.GetApiKeyAsync(token, cancellationToken));

    /// <summary>The sound effects the bot can play. Needs <see cref="ApiPermissions.SfxPlay"/>.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the playable sound effects.</returns>
    public Task<IReadOnlyList<SfxTrigger>> GetSfxTriggersAsync(CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.GetSfxAsync(token, cancellationToken));

    /// <summary>Plays a sound effect where the user is in voice. Needs <see cref="ApiPermissions.SfxPlay"/>.</summary>
    /// <param name="command">The <see cref="SfxTrigger.Command"/> to play.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the sound file the bot picked.</returns>
    public Task<string> PlaySfxAsync(string command, CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.PlaySfxAsync(token, command, cancellationToken));

    /// <summary>The voice channels of every server that has approved the user. Needs <see cref="ApiPermissions.VoiceControl"/>.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is each server with its voice channels.</returns>
    public Task<IReadOnlyList<VoiceGuild>> GetVoiceChannelsAsync(CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.GetVoiceChannelsAsync(token, cancellationToken));

    /// <summary>Moves the bot into a voice channel. Needs <see cref="ApiPermissions.VoiceControl"/>.</summary>
    /// <param name="channelId">The <see cref="VoiceChannel.Id"/> to join.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has joined.</returns>
    public Task JoinVoiceAsync(string channelId, CancellationToken cancellationToken = default)
        => CallBotAsync(token => Done(_botActions.JoinVoiceAsync(token, channelId, cancellationToken)));

    /// <summary>Disconnects the bot from voice. Needs <see cref="ApiPermissions.VoiceControl"/>.</summary>
    /// <param name="guildId">The server to leave; null leaves the one the user is in voice in.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has left.</returns>
    public Task LeaveVoiceAsync(string? guildId = null, CancellationToken cancellationToken = default)
        => CallBotAsync(token => Done(_botActions.LeaveVoiceAsync(token, guildId, cancellationToken)));

    /// <summary>
    /// The streamer's advanced commands, for triggering or switching on and off. Needs
    /// <see cref="ApiPermissions.CommandsTrigger"/> or <see cref="ApiPermissions.CommandsManage"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the commands.</returns>
    public Task<IReadOnlyList<TriggerableCommand>> GetTriggerableCommandsAsync(CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.GetCommandsAsync(token, cancellationToken));

    /// <summary>Fires an advanced command for free. Needs <see cref="ApiPermissions.CommandsTrigger"/>.</summary>
    /// <param name="commandId">The <see cref="TriggerableCommand.Id"/> to fire.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has fired it.</returns>
    public Task TriggerCommandAsync(int commandId, CancellationToken cancellationToken = default)
        => CallBotAsync(token => Done(_botActions.TriggerCommandAsync(token, commandId, cancellationToken)));

    /// <summary>Enables, disables or toggles an advanced command. Needs <see cref="ApiPermissions.CommandsManage"/>.</summary>
    /// <param name="commandId">The <see cref="TriggerableCommand.Id"/> to change.</param>
    /// <param name="enabled">True to enable, false to disable, null to toggle.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is whether the command is enabled now.</returns>
    public Task<bool> SetCommandEnabledAsync(int commandId, bool? enabled, CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.SetCommandEnabledAsync(token, commandId, enabled, cancellationToken));

    /// <summary>Starts a loyalty-points raffle in the streamer's chat. Needs <see cref="ApiPermissions.RaffleStart"/>.</summary>
    /// <param name="amount">The prize in loyalty points.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the raffle has started.</returns>
    public Task StartRaffleAsync(int amount, CancellationToken cancellationToken = default)
        => CallBotAsync(token => Done(_botActions.StartRaffleAsync(token, amount, cancellationToken)));

    /// <summary>
    /// Makes a Twitch clip of the user's live stream; the bot posts the link in their chat once Twitch has
    /// finished it. Needs <see cref="ApiPermissions.ClipsCreate"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once Twitch has accepted the clip.</returns>
    public Task CreateClipAsync(CancellationToken cancellationToken = default)
        => CallBotAsync(token => Done(_botActions.CreateClipAsync(token, cancellationToken)));

    /// <summary>The videos that can be played on the shared overlay. Needs <see cref="ApiPermissions.VideosPlay"/>.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the videos.</returns>
    public Task<IReadOnlyList<SharedVideo>> GetSharedVideosAsync(CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.GetSharedVideosAsync(token, cancellationToken));

    /// <summary>Plays a video on every connected shared overlay. Needs <see cref="ApiPermissions.VideosPlay"/>.</summary>
    /// <param name="videoId">The <see cref="SharedVideo.Id"/> to play.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result says whether it was sent and to how many overlays; a cooldown isn't an exception.</returns>
    public Task<SharedVideoPlayResult> PlaySharedVideoAsync(int videoId, CancellationToken cancellationToken = default)
        => CallBotAsync(token => _botActions.PlaySharedVideoAsync(token, videoId, cancellationToken));

    /// <summary>Gives a result-less call a result, so it can go through <see cref="CallBotAsync{T}"/>.</summary>
    /// <param name="call">The call to await.</param>
    /// <returns>A task whose result is always true, once <paramref name="call"/> has completed.</returns>
    private static async Task<bool> Done(Task call)
    {
        await call.ConfigureAwait(false);
        return true;
    }

    /// <summary>Runs a call with the saved token, discarding that token if the bot rejects it.</summary>
    /// <typeparam name="T">The call's result.</typeparam>
    /// <param name="call">Sends the request with the given token.</param>
    /// <returns>A task whose result is the call's.</returns>
    private async Task<T> CallBotAsync<T>(Func<string, Task<T>> call)
    {
        (int Logins, int Logouts) sentWith;
        string token;
        // Read together, so no login can be saved between the counts and the token they describe.
        lock (_tokenStoreLock)
        {
            sentWith = (_loginCount, LogoutCount);
            token = _tokenStore.Load() ?? throw new InvalidOperationException("No companion token saved — log in first.");
        }

        if (_requiredLogin.Value is { } required && required.Token != token)
        {
            throw new InvalidOperationException("The login changed after this was started, so the bot wasn't asked.");
        }

        try
        {
            return await call(token).ConfigureAwait(false);
        }
        catch (CompanionAuthException rejection)
        {
            DiscardRejectedLogin(token, sentWith, rejection);
            throw;
        }
    }

    /// <summary>Discards <paramref name="rejected"/> if it's still the saved token, and raises <see cref="LoginRejected"/>.</summary>
    /// <param name="rejected">The token the bot refused.</param>
    /// <param name="sentWith">The login and logout counts when it was read.</param>
    /// <param name="rejection">Why it was refused.</param>
    private void DiscardRejectedLogin(string rejected, (int Logins, int Logouts) sentWith, CompanionAuthException rejection)
    {
        try
        {
            lock (_tokenStoreLock)
            {
                // A login saved meanwhile is kept.
                if (_tokenStore.Load() != rejected)
                {
                    return;
                }

                DiscardTokenAndStop();
            }

            RaiseLoggedOutInBackground();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The caller still gets the rejection, and is still asked to log in.
            Trace.TraceError("Couldn't discard the rejected login: {0}", ex);
            ReportNotDiscarded(sentWith, ex);
        }

        EventHandler<CompanionAuthException>? subscribers = LoginRejected;
        _ = Task.Run(() => SubscriberInvoker.Raise(
            subscribers, this, rejection, ex => Trace.TraceError("A LoginRejected subscriber threw: {0}", ex)));
    }

    /// <summary>Raises <see cref="RejectedLoginNotDiscarded"/> on a thread-pool thread.</summary>
    /// <param name="sentWith">The login and logout counts when the rejected token was read.</param>
    /// <param name="failure">Why it couldn't be discarded.</param>
    private void ReportNotDiscarded((int Logins, int Logouts) sentWith, Exception failure)
    {
        var args = new RejectedLoginNotDiscardedEventArgs(
            failure, () => sentWith == (Volatile.Read(ref _loginCount), LogoutCount));
        EventHandler<RejectedLoginNotDiscardedEventArgs>? subscribers = RejectedLoginNotDiscarded;
        _ = Task.Run(() => SubscriberInvoker.Raise(
            subscribers, this, args, ex => Trace.TraceError("A RejectedLoginNotDiscarded subscriber threw: {0}", ex)));
    }

    /// <summary>A server joined. A class, so each join is distinct from earlier ones to the same server.</summary>
    /// <param name="guildId">The server.</param>
    /// <param name="token">The token of the login that joined it.</param>
    internal sealed class JoinedServer(string guildId, string token)
    {
        /// <summary>The server.</summary>
        public string GuildId { get; } = guildId;

        /// <summary>The token of the login that joined it.</summary>
        public string Token { get; } = token;
    }

    /// <summary>The login a bot action was started with.</summary>
    /// <param name="Token">Its token; null when there was none.</param>
    private sealed record RequiredLogin(string? Token);

    /// <summary>Holds the server last joined, apart from the client so a replacement can share it.</summary>
    private sealed class VoiceMemory
    {
        /// <summary>The server joined and the login that joined it; null when there isn't one.</summary>
        public JoinedServer? Joined;
    }
}
