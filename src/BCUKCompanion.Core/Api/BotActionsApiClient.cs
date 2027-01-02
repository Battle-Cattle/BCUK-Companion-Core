using System.Text.Json;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.Core.Api;

/// <summary>
/// The bot's action routes (<c>/api/streamdeck/...</c>) and <c>GET /api/key</c>. Each call takes the
/// token to send, so <see cref="CompanionClient"/> knows which one a rejection is about.
/// </summary>
internal sealed class BotActionsApiClient
{
    private readonly CompanionApiClient _api;

    /// <summary>Creates the client.</summary>
    /// <param name="api">Sends the requests.</param>
    public BotActionsApiClient(CompanionApiClient api)
    {
        _api = api;
    }

    /// <summary>GET /api/key.</summary>
    /// <param name="token">The bearer token to ask about.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is what the key is and can do.</returns>
    public async Task<ApiKeyInfo> GetApiKeyAsync(string token, CancellationToken cancellationToken)
    {
        ApiKeyResponse parsed = await GetAsync<ApiKeyResponse>(token, "/api/key", "Checking the login", cancellationToken).ConfigureAwait(false);
        return new ApiKeyInfo
        {
            Name = parsed.Name ?? string.Empty,
            Permissions = parsed.Permissions ?? [],
            ExpiresAt = parsed.ExpiresAt,
            Owner = parsed.Owner,
            Servers = parsed.Servers ?? [],
        };
    }

    /// <summary>GET /api/streamdeck/sfx.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the playable sound effects.</returns>
    public async Task<IReadOnlyList<SfxTrigger>> GetSfxAsync(string token, CancellationToken cancellationToken)
    {
        SfxListResponse parsed = await GetAsync<SfxListResponse>(token, "/api/streamdeck/sfx", "Fetching sound effects", cancellationToken).ConfigureAwait(false);
        return (IReadOnlyList<SfxTrigger>?)parsed.Triggers ?? [];
    }

    /// <summary>POST /api/streamdeck/sfx.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="command">The sound effect's command.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the sound file the bot played.</returns>
    public async Task<string> PlaySfxAsync(string token, string command, CancellationToken cancellationToken)
    {
        SfxPlayResponse parsed = await PostAsync<SfxPlayResponse>(
            token, "/api/streamdeck/sfx", new { command }, "Playing a sound effect", cancellationToken).ConfigureAwait(false);
        return parsed.File ?? string.Empty;
    }

    /// <summary>GET /api/streamdeck/voice/channels.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the approved servers and their voice channels.</returns>
    public async Task<IReadOnlyList<VoiceGuild>> GetVoiceChannelsAsync(string token, CancellationToken cancellationToken)
    {
        VoiceChannelsResponse parsed = await GetAsync<VoiceChannelsResponse>(
            token, "/api/streamdeck/voice/channels", "Fetching voice channels", cancellationToken).ConfigureAwait(false);
        return (IReadOnlyList<VoiceGuild>?)parsed.Guilds ?? [];
    }

    /// <summary>POST /api/streamdeck/voice/join.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="channelId">The voice channel to join.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has joined.</returns>
    public Task JoinVoiceAsync(string token, string channelId, CancellationToken cancellationToken) =>
        PostAsync<DoneResponse>(token, "/api/streamdeck/voice/join", new { channelId }, "Joining voice", cancellationToken);

    /// <summary>POST /api/streamdeck/voice/leave.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="guildId">The server to leave, or null for wherever the user is.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has left.</returns>
    public Task LeaveVoiceAsync(string token, string? guildId, CancellationToken cancellationToken)
    {
        object body = guildId is null ? new { } : new { guildId };
        return PostAsync<DoneResponse>(token, "/api/streamdeck/voice/leave", body, "Leaving voice", cancellationToken);
    }

    /// <summary>GET /api/streamdeck/advanced-commands.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the streamer's advanced commands.</returns>
    public async Task<IReadOnlyList<TriggerableCommand>> GetCommandsAsync(string token, CancellationToken cancellationToken)
    {
        TriggerableCommandsResponse parsed = await GetAsync<TriggerableCommandsResponse>(
            token, "/api/streamdeck/advanced-commands", "Fetching commands", cancellationToken).ConfigureAwait(false);
        return (IReadOnlyList<TriggerableCommand>?)parsed.Commands ?? [];
    }

    /// <summary>POST /api/streamdeck/advanced-commands/trigger.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="commandId">The command to fire.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the bot has fired it.</returns>
    public Task TriggerCommandAsync(string token, int commandId, CancellationToken cancellationToken) =>
        PostAsync<DoneResponse>(token, "/api/streamdeck/advanced-commands/trigger", new { commandId }, "Triggering a command", cancellationToken);

    /// <summary>POST /api/streamdeck/advanced-commands/enabled.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="commandId">The command to change.</param>
    /// <param name="enabled">Whether to enable it, or null to toggle it.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is whether the command is enabled now.</returns>
    public async Task<bool> SetCommandEnabledAsync(string token, int commandId, bool? enabled, CancellationToken cancellationToken)
    {
        // The bot toggles only when "enabled" is absent; an explicit null is refused.
        object body = enabled is null ? new { commandId } : new { commandId, enabled };
        CommandEnabledResponse parsed = await PostAsync<CommandEnabledResponse>(
            token, "/api/streamdeck/advanced-commands/enabled", body, "Updating a command", cancellationToken).ConfigureAwait(false);
        return parsed.IsEnabled;
    }

    /// <summary>POST /api/streamdeck/raffle.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="amount">The prize in loyalty points.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once the raffle has started.</returns>
    public Task StartRaffleAsync(string token, int amount, CancellationToken cancellationToken) =>
        PostAsync<DoneResponse>(token, "/api/streamdeck/raffle", new { amount }, "Starting a raffle", cancellationToken);

    /// <summary>POST /api/streamdeck/clip.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that completes once Twitch has accepted the clip.</returns>
    /// <exception cref="CompanionApiException">No clip was made; the message says why.</exception>
    public async Task CreateClipAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            await PostAsync<DoneResponse>(token, "/api/streamdeck/clip", new { }, "Making a clip", cancellationToken).ConfigureAwait(false);
        }
        catch (CompanionApiException refusal) when (DescribeClipRefusal(refusal.Message) is { } reason)
        {
            throw new CompanionApiException(reason, refusal.StatusCode);
        }
    }

    /// <summary>What to tell the user about one of the clip route's <c>error</c> codes.</summary>
    /// <param name="error">The bot's <c>error</c> string.</param>
    /// <returns>The message, or null when <paramref name="error"/> isn't one of the route's codes.</returns>
    private static string? DescribeClipRefusal(string error) => error switch
    {
        "stream_offline" => "Your stream is offline, so there's nothing to clip.",
        "clip_cooldown" => "A clip is being made or was made recently — try again in a couple of minutes.",
        "rate_limited" => "Twitch is limiting clips right now — try again shortly.",
        "clip_not_authorised" => "The bot can't clip your channel — reconnect Twitch to the bot, then try again.",
        "clip_failed" => "Twitch couldn't make the clip — try again.",
        "not_a_streamer" => "The bot doesn't have you set up as a streamer, so it can't make clips.",
        _ => null,
    };

    /// <summary>GET /api/streamdeck/shared-videos.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the enabled shared videos.</returns>
    public async Task<IReadOnlyList<SharedVideo>> GetSharedVideosAsync(string token, CancellationToken cancellationToken)
    {
        SharedVideosResponse parsed = await GetAsync<SharedVideosResponse>(
            token, "/api/streamdeck/shared-videos", "Fetching shared videos", cancellationToken).ConfigureAwait(false);
        return (IReadOnlyList<SharedVideo>?)parsed.Videos ?? [];
    }

    /// <summary>POST /api/streamdeck/shared-videos/trigger.</summary>
    /// <param name="token">The bearer token.</param>
    /// <param name="videoId">The video to play.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result says whether it was sent, and to how many overlays.</returns>
    public async Task<SharedVideoPlayResult> PlaySharedVideoAsync(string token, int videoId, CancellationToken cancellationToken)
    {
        SharedVideoTriggerResponse parsed = await PostAsync<SharedVideoTriggerResponse>(
            token, "/api/streamdeck/shared-videos/trigger", new { videoId }, "Playing a shared video", cancellationToken).ConfigureAwait(false);
        return new SharedVideoPlayResult(parsed.Triggered, parsed.Reached, parsed.Reason);
    }

    /// <summary>Sends an authenticated GET.</summary>
    /// <typeparam name="TResponse">The response body's shape.</typeparam>
    /// <param name="token">The bearer token.</param>
    /// <param name="path">The API path.</param>
    /// <param name="operationDescription">Names the request in error messages.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the parsed response.</returns>
    private Task<TResponse> GetAsync<TResponse>(string token, string path, string operationDescription, CancellationToken cancellationToken)
        where TResponse : ApiEnvelope
        => _api.SendWithTokenAsync<TResponse>(token, new ApiRequest(HttpMethod.Get, path, null, operationDescription), cancellationToken);

    /// <summary>Sends an authenticated POST with a JSON body.</summary>
    /// <typeparam name="TResponse">The response body's shape.</typeparam>
    /// <param name="token">The bearer token.</param>
    /// <param name="path">The API path.</param>
    /// <param name="body">The request body.</param>
    /// <param name="operationDescription">Names the request in error messages.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the parsed response.</returns>
    private Task<TResponse> PostAsync<TResponse>(string token, string path, object body, string operationDescription, CancellationToken cancellationToken)
        where TResponse : ApiEnvelope
        => _api.SendWithTokenAsync<TResponse>(token, new ApiRequest(HttpMethod.Post, path, JsonSerializer.Serialize(body), operationDescription), cancellationToken);
}
