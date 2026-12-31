namespace BCUKCompanion.Core;

/// <summary>
/// The login is fine but isn't allowed to do this (403 <c>missing_permission</c>): logging in again
/// and allowing <see cref="Permission"/> fixes it. The user stays logged in.
/// </summary>
public sealed class CompanionPermissionException : CompanionApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="permission">The permission the bot said is missing, or null if it didn't name one.</param>
    /// <param name="statusCode">The HTTP status the bot answered with, if any.</param>
    public CompanionPermissionException(string? permission, int? statusCode = null)
        : base(Explain(permission), statusCode)
    {
        Permission = permission;
    }

    /// <summary>The missing permission (see <see cref="ApiPermissions"/>), or null if the bot didn't name it.</summary>
    public string? Permission { get; }

    /// <summary>The message for a missing permission.</summary>
    /// <param name="permission">The missing permission, if named.</param>
    /// <returns>What isn't allowed and how to allow it.</returns>
    private static string Explain(string? permission) =>
        permission is null
            ? "This login isn't allowed to do that. Log in again to allow it."
            : $"This login isn't allowed to: {ApiPermissions.Describe(permission)}. Log in again to allow it.";
}
