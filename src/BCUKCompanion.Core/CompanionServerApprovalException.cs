namespace BCUKCompanion.Core;

/// <summary>
/// The login is fine but the user isn't approved to use it in the server the action targets, or in
/// any server (403). An Admin of the server has to approve them. The user stays logged in.
/// </summary>
public sealed class CompanionServerApprovalException : CompanionApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed, for the user or the log.</param>
    /// <param name="statusCode">The HTTP status the bot answered with, if any.</param>
    public CompanionServerApprovalException(string message, int? statusCode = null)
        : base(message, statusCode)
    {
    }
}
