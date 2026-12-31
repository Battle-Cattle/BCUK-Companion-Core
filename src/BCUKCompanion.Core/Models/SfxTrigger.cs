using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Models;

/// <summary>A sound effect the bot can play, as returned by GET /api/streamdeck/sfx.</summary>
public sealed class SfxTrigger
{
    /// <summary>The command that plays it, as given to <see cref="CompanionClient.PlaySfxAsync"/>.</summary>
    [JsonPropertyName("triggerCommand")]
    public string Command { get; set; } = string.Empty;

    /// <summary>The category it's filed under, or null for none.</summary>
    [JsonPropertyName("categoryName")]
    public string? Category { get; set; }

    /// <summary>What it sounds like, or null when not described.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }
}
