using System.Text.Json.Serialization;

namespace BCUKCompanion.Core.Models;

/// <summary>What the saved login is and can do, as returned by GET /api/key.</summary>
public sealed class ApiKeyInfo
{
    /// <summary>The key's name on the bot's API Keys page.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>What it may do (see <see cref="ApiPermissions"/>).</summary>
    [JsonPropertyName("permissions")]
    public IReadOnlyList<string> Permissions { get; set; } = [];

    /// <summary>When it expires if it isn't used again.</summary>
    [JsonPropertyName("expiresAt")]
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Who it belongs to.</summary>
    [JsonPropertyName("owner")]
    public ApiKeyOwner? Owner { get; set; }

    /// <summary>The approval state in every server the user has asked to use keys in.</summary>
    [JsonPropertyName("servers")]
    public IReadOnlyList<ApiKeyServer> Servers { get; set; } = [];
}

/// <summary>Who a key belongs to.</summary>
public sealed class ApiKeyOwner
{
    /// <summary>The user's name, or null when the bot doesn't have it.</summary>
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }
}

/// <summary>A key's approval in one server.</summary>
public sealed class ApiKeyServer
{
    /// <summary>The <see cref="Status"/> of a server that has approved the user.</summary>
    public const string Approved = "approved";

    /// <summary>The server's Discord ID.</summary>
    [JsonPropertyName("guildId")]
    public string GuildId { get; set; } = string.Empty;

    /// <summary>The server's name, or null when the bot doesn't have it.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>The request's state, e.g. <c>approved</c> or <c>pending</c>.</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>True when the key is older than the server's last revoke, so it is refused there until the user logs in again.</summary>
    [JsonPropertyName("regenerateRequired")]
    public bool RegenerateRequired { get; set; }
}
