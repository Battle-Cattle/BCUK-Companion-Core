using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Models;

/// <summary>A video the bot can play on every connected shared overlay, as returned by GET /api/streamdeck/shared-videos.</summary>
public sealed class SharedVideo
{
    /// <summary>The video's ID, as given to <see cref="CompanionClient.PlaySharedVideoAsync"/>.</summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    /// <summary>The video's name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>How many of the connected overlays have the video stored.</summary>
    [JsonPropertyName("ready")]
    public int Ready { get; set; }

    /// <summary>How many overlays are connected.</summary>
    [JsonPropertyName("connected")]
    public int Connected { get; set; }
}

/// <summary>What happened to a request to play a shared video.</summary>
/// <param name="Triggered">False when the bot sent nothing, e.g. during its cooldown.</param>
/// <param name="Reached">How many overlays it was sent to; 0 when none was connected.</param>
/// <param name="Reason">Why nothing was sent (e.g. <c>cooldown</c>), or null when it was.</param>
public sealed record SharedVideoPlayResult(bool Triggered, int Reached, string? Reason);
