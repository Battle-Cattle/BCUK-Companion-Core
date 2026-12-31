namespace BCUKCompanion.Core;

/// <summary>The bot refused the key because it went unused for too long (401 <c>key_expired</c>): the user has to log in again.</summary>
public sealed class CompanionKeyExpiredException : CompanionAuthException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed, for the user or the log.</param>
    /// <param name="statusCode">The HTTP status the bot answered with, if any.</param>
    public CompanionKeyExpiredException(string message, int? statusCode = null)
        : base(message, statusCode)
    {
    }
}
