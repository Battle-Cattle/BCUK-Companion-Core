using System.Text.Json.Serialization;
using BCUKCompanion.Core.Models;

namespace BCUKCompanion.Core.Api;

/// <summary>The response of a bot action with nothing to report but success.</summary>
internal sealed class DoneResponse : ApiEnvelope
{
}

/// <summary>The response of GET /api/streamdeck/sfx.</summary>
internal sealed class SfxListResponse : ApiEnvelope
{
    /// <summary>Gets or sets the playable sound effects.</summary>
    [JsonPropertyName("triggers")]
    public List<SfxTrigger>? Triggers { get; set; }
}

/// <summary>The response of POST /api/streamdeck/sfx.</summary>
internal sealed class SfxPlayResponse : ApiEnvelope
{
    /// <summary>Gets or sets the sound file the bot picked.</summary>
    [JsonPropertyName("file")]
    public string? File { get; set; }
}

/// <summary>The response of GET /api/streamdeck/voice/channels.</summary>
internal sealed class VoiceChannelsResponse : ApiEnvelope
{
    /// <summary>Gets or sets the approved servers and their voice channels.</summary>
    [JsonPropertyName("guilds")]
    public List<VoiceGuild>? Guilds { get; set; }
}

/// <summary>The response of GET /api/streamdeck/advanced-commands.</summary>
internal sealed class TriggerableCommandsResponse : ApiEnvelope
{
    /// <summary>Gets or sets the streamer's advanced commands.</summary>
    [JsonPropertyName("commands")]
    public List<TriggerableCommand>? Commands { get; set; }
}

/// <summary>The response of POST /api/streamdeck/advanced-commands/enabled.</summary>
internal sealed class CommandEnabledResponse : ApiEnvelope
{
    /// <summary>Gets or sets whether the command is enabled now.</summary>
    [JsonPropertyName("isEnabled")]
    public bool IsEnabled { get; set; }
}

/// <summary>The response of GET /api/streamdeck/shared-videos.</summary>
internal sealed class SharedVideosResponse : ApiEnvelope
{
    /// <summary>Gets or sets the enabled shared videos.</summary>
    [JsonPropertyName("videos")]
    public List<SharedVideo>? Videos { get; set; }
}

/// <summary>The response of POST /api/streamdeck/shared-videos/trigger.</summary>
internal sealed class SharedVideoTriggerResponse : ApiEnvelope
{
    /// <summary>Gets or sets whether the video was sent.</summary>
    [JsonPropertyName("triggered")]
    public bool Triggered { get; set; }

    /// <summary>Gets or sets how many overlays it was sent to.</summary>
    [JsonPropertyName("reached")]
    public int Reached { get; set; }

    /// <summary>Gets or sets why it wasn't sent.</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>The response of GET /api/key.</summary>
internal sealed class ApiKeyResponse : ApiEnvelope
{
    /// <summary>Gets or sets the key's name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Gets or sets what the key may do.</summary>
    [JsonPropertyName("permissions")]
    public List<string>? Permissions { get; set; }

    /// <summary>Gets or sets when the key expires if unused.</summary>
    [JsonPropertyName("expiresAt")]
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Gets or sets who the key belongs to.</summary>
    [JsonPropertyName("owner")]
    public ApiKeyOwner? Owner { get; set; }

    /// <summary>Gets or sets the key's approval per server.</summary>
    [JsonPropertyName("servers")]
    public List<ApiKeyServer>? Servers { get; set; }
}
