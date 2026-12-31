using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace BCUKCompanion.Core.Tokens;

/// <summary>
/// Stores the companion token on disk, encrypted with Windows DPAPI
/// (CurrentUser scope) so the plaintext token never touches disk and can
/// only be decrypted by the same Windows user account that saved it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiFileTokenStore : ITokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BCUKCompanion.Token.v1");

    private readonly string _filePath;
    private readonly string _tempPath;
    // Holds a hash of the token a browser login saved; a pasted token has none.
    private readonly string _browserMarkPath;

    /// <summary>Creates a store that keeps the encrypted token at <paramref name="filePath"/>.</summary>
    /// <param name="filePath">The token file's path.</param>
    public DpapiFileTokenStore(string filePath)
    {
        _filePath = filePath;
        _tempPath = filePath + ".tmp";
        _browserMarkPath = filePath + ".browser";
    }

    /// <summary>Reads and decrypts the saved token.</summary>
    /// <returns>The token, or null if none is saved or it can't be decrypted (e.g. it was saved by another Windows user). An I/O or access error reading the file propagates.</returns>
    public string? Load()
    {
        if (!File.Exists(_filePath))
        {
            return null;
        }

        try
        {
            byte[] encrypted = File.ReadAllBytes(_filePath);
            byte[] decrypted = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch (CryptographicException)
        {
            // Blob is corrupted or was written by a different user/machine — treat as logged out.
            return null;
        }
    }

    /// <summary>Encrypts <paramref name="token"/> for the current Windows user and replaces the saved token file with it.</summary>
    /// <param name="token">The companion bearer token to save.</param>
    public void Save(string token)
    {
        // A mark for another token goes only once the new one is written, so a failed save keeps it.
        // One that could be for this token goes first: a pasted token must never stay marked.
        bool markedForAnother = IsMarkedForAnother(token);
        if (!markedForAnother)
        {
            DeleteIfFolderExists(_browserMarkPath);
        }

        byte[] plaintext = Encoding.UTF8.GetBytes(token);
        try
        {
            byte[] encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);

            // Written to a temp file, flushed to disk, then swapped in, so a crash or power loss
            // mid-write can't leave a truncated blob that silently logs the user out. A failed
            // write deletes the temp file, so no copy of the token is left behind.
            AtomicFile.WriteAllBytes(_filePath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        if (markedForAnother)
        {
            TryDeleteMark();
        }
    }

    /// <summary>
    /// Saves <paramref name="token"/> and marks it as issued by a browser login. Failing to write
    /// the mark is only traced: the login still works, and its key just isn't revoked when replaced.
    /// </summary>
    /// <param name="token">The issued token.</param>
    public void SaveFromBrowserLogin(string token)
    {
        Save(token);
        try
        {
            AtomicFile.WriteAllBytes(_browserMarkPath, Hash(token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Couldn't note that a browser login issued the token: {0}", ex.Message);
        }
    }

    /// <summary>Whether a browser login saved <paramref name="token"/>.</summary>
    /// <param name="token">The saved token to ask about.</param>
    /// <returns>True when the mark matches it; false without one, or when it can't be read.</returns>
    public bool IsFromBrowserLogin(string token)
    {
        try
        {
            return File.Exists(_browserMarkPath) && File.ReadAllBytes(_browserMarkPath).AsSpan().SequenceEqual(Hash(token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether there's a readable mark that's for some token other than <paramref name="token"/>.</summary>
    /// <param name="token">The token about to be saved.</param>
    /// <returns>False without a mark, or when it can't be read.</returns>
    private bool IsMarkedForAnother(string token)
    {
        try
        {
            return File.Exists(_browserMarkPath) && !File.ReadAllBytes(_browserMarkPath).AsSpan().SequenceEqual(Hash(token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes a mark that no longer matters; failing is only traced, as it matches no saved token.</summary>
    private void TryDeleteMark()
    {
        try
        {
            DeleteIfFolderExists(_browserMarkPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Couldn't delete the old browser login's mark: {0}", ex.Message);
        }
    }

    /// <summary>The mark for a token.</summary>
    /// <param name="token">The token.</param>
    /// <returns>Its SHA-256 hash.</returns>
    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>Deletes the saved token file, and any temp copy an interrupted <see cref="Save"/> left behind.</summary>
    public void Clear()
    {
        // No File.Exists checks: it reports false when it can't check (e.g. access denied), which
        // would silently leave a token behind. File.Delete is a no-op for a missing file, but
        // throws if the folder itself is missing (nothing was ever saved).
        DeleteIfFolderExists(_filePath);
        DeleteIfFolderExists(_tempPath);
        // Not allowed to fail a logout whose token is already gone: it still has to be revoked.
        TryDeleteMark();
    }

    /// <summary>Deletes <paramref name="path"/>; a missing file or folder is not an error.</summary>
    /// <param name="path">The full path of the file to delete.</param>
    private static void DeleteIfFolderExists(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
