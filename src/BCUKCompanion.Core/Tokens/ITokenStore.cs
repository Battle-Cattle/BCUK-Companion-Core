namespace BCUKCompanion.Core.Tokens;

/// <summary>
/// Persists the single companion-app bearer token between app runs.
/// </summary>
public interface ITokenStore
{
    /// <summary>Returns the stored token, or null if none has been saved.</summary>
    /// <returns>The saved bearer token, or null if none has been saved. An implementation may also return null for a token it can't decode; see each implementation for which errors it throws instead.</returns>
    string? Load();

    /// <summary>Persists (overwriting any existing) token.</summary>
    /// <param name="token">The companion bearer token to save.</param>
    void Save(string token);

    /// <summary>
    /// Persists a token a browser login issued to this app, remembering that it did, so the next
    /// browser login may revoke it. A store that doesn't remember keeps the default, which only
    /// saves it.
    /// </summary>
    /// <param name="token">The issued token.</param>
    void SaveFromBrowserLogin(string token) => Save(token);

    /// <summary>
    /// Whether <paramref name="token"/> was saved by <see cref="SaveFromBrowserLogin"/> and not
    /// since saved by <see cref="Save"/> or cleared. A pasted key may be shared with another
    /// device, so false whenever that isn't known; never throws.
    /// </summary>
    /// <param name="token">The saved token to ask about.</param>
    /// <returns>True only when a browser login issued it to this app.</returns>
    bool IsFromBrowserLogin(string token) => false;

    /// <summary>Deletes any stored token, if present.</summary>
    void Clear();
}
