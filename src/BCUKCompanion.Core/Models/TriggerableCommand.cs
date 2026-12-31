using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Models;

/// <summary>
/// One of the streamer's advanced commands, as returned by GET /api/streamdeck/advanced-commands:
/// what a login needs to trigger, enable or disable it. Unlike <see cref="AdvancedCommand"/>, it
/// doesn't need the events permission.
/// </summary>
public sealed class TriggerableCommand
{
    /// <summary>The command's ID on the bot.</summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    /// <summary>The command's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The chat trigger, or null for a command chat can't use.</summary>
    [JsonPropertyName("trigger")]
    public string? Trigger { get; set; }

    /// <summary>What a use costs a viewer, in channel points.</summary>
    [JsonPropertyName("pointCost")]
    public int PointCost { get; set; }

    /// <summary>Whether the command can currently be used.</summary>
    [JsonPropertyName("isEnabled")]
    public bool IsEnabled { get; set; }
}
