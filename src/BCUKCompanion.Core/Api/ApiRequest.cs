namespace BCUKCompanion.Core.Api;

/// <summary>One request to a bot API route, apart from who is asking.</summary>
/// <param name="Method">The HTTP method to send.</param>
/// <param name="Path">The bot API path, relative to the bot host.</param>
/// <param name="JsonBody">The JSON request body, or null to send none.</param>
/// <param name="Description">Names the request in error messages, e.g. "Playing a sound effect".</param>
internal sealed record ApiRequest(HttpMethod Method, string Path, string? JsonBody, string Description);
