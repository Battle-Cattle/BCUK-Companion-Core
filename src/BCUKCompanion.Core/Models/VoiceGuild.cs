using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Models;

/// <summary>A server that has approved the user, with its voice channels, as returned by GET /api/streamdeck/voice/channels.</summary>
public sealed class VoiceGuild
{
    /// <summary>The server's Discord ID, as given to <see cref="CompanionClient.LeaveVoiceAsync"/>.</summary>
    [JsonPropertyName("guildId")]
    public string GuildId { get; set; } = string.Empty;

    /// <summary>The server's name, or null when the bot doesn't have it.</summary>
    [JsonPropertyName("guildName")]
    public string? GuildName { get; set; }

    /// <summary>The server's voice channels; empty when the bot couldn't list them.</summary>
    [JsonPropertyName("channels")]
    public IReadOnlyList<VoiceChannel> Channels { get; set; } = [];
}

/// <summary>One voice channel the bot can join.</summary>
public sealed class VoiceChannel
{
    /// <summary>The channel's Discord ID, as given to <see cref="CompanionClient.JoinVoiceAsync"/>.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>The channel's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}
