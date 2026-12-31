using System.Net;

namespace BCUKCompanion.Core.Api;

/// <summary>Turns a refused bot API request into the exception that says why.</summary>
internal static class ApiErrors
{
    /// <summary>The bot's <c>error</c> code for a key that lacks a route's permission.</summary>
    internal const string MissingPermission = "missing_permission";

    /// <summary>The start of the bot's <c>error</c> text for a user a server hasn't approved.</summary>
    private const string NotApproved = "Key not approved";

    /// <summary>The exception for a non-success response.</summary>
    /// <param name="statusCode">The response's HTTP status.</param>
    /// <param name="body">The response body text.</param>
    /// <param name="operationDescription">Names the request in error messages, e.g. "Fetching rewards".</param>
    /// <returns>A <see cref="CompanionAuthException"/> or <see cref="CompanionApiException"/>, or the subclass of either matching the bot's reason.</returns>
    internal static Exception From(HttpStatusCode statusCode, string body, string operationDescription)
    {
        string? error = JsonHelpers.TryGetString(body, "error");
        int status = (int)statusCode;
        return statusCode switch
        {
            HttpStatusCode.Unauthorized => Rejected(error, status),
            HttpStatusCode.Forbidden when error == MissingPermission =>
                new CompanionPermissionException(JsonHelpers.TryGetString(body, "permission"), status),
            HttpStatusCode.Forbidden when error?.StartsWith(NotApproved, StringComparison.Ordinal) == true =>
                new CompanionServerApprovalException("A server Admin hasn't approved you to do that there yet.", status),
            _ => new CompanionApiException(error ?? $"{operationDescription} failed with status {status}.", status),
        };
    }

    /// <summary>The exception for a 401.</summary>
    /// <param name="error">The bot's <c>error</c> string, if any.</param>
    /// <param name="status">The HTTP status.</param>
    /// <returns>A <see cref="CompanionKeyExpiredException"/> for <c>key_expired</c>, otherwise a <see cref="CompanionAuthException"/>.</returns>
    private static CompanionAuthException Rejected(string? error, int status) =>
        error == "key_expired"
            ? new CompanionKeyExpiredException("Your login expired because it wasn't used for a while — log in again.", status)
            : new CompanionAuthException(error ?? "The companion token was rejected — log in again.", status);
}
