using BCUKCompanion.Core.Tokens;
using Xunit;

namespace BCUKCompanion.Core.Tests;

#pragma warning disable CA1416 // Runtime-guarded below (Skip.IfNot) to only run on Windows.
public class DpapiFileTokenStoreTests
{
    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void RoundTripsSaveLoadClear()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        var store = new DpapiFileTokenStore(path);
        try
        {
            Assert.Null(store.Load());

            store.Save("super-secret-token");
            Assert.Equal("super-secret-token", store.Load());

            store.Clear();
            Assert.Null(store.Load());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void OnlyABrowserLoginsTokenIsRememberedAsOne()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        var store = new DpapiFileTokenStore(path);
        try
        {
            store.SaveFromBrowserLogin("issued");
            Assert.Equal("issued", store.Load());
            Assert.True(new DpapiFileTokenStore(path).IsFromBrowserLogin("issued"));
            Assert.False(store.IsFromBrowserLogin("other"));

            // Pasting the very same token means it's now shared.
            store.Save("issued");
            Assert.False(store.IsFromBrowserLogin("issued"));

            store.SaveFromBrowserLogin("issued");
            using (new FileStream(path + ".browser", FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.False(store.IsFromBrowserLogin("issued"));
            }

            store.Clear();
            Assert.False(File.Exists(path + ".browser"));
        }
        finally
        {
            store.Clear();
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void AMarkThatCannotBeWritten_StillSavesTheLogin()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        // A folder where the mark's temp file goes makes writing the mark fail.
        string blocker = path + ".browser" + AtomicFile.TempSuffix;
        Directory.CreateDirectory(blocker);
        var store = new DpapiFileTokenStore(path);
        try
        {
            store.SaveFromBrowserLogin("issued");

            Assert.Equal("issued", store.Load());
            Assert.False(store.IsFromBrowserLogin("issued"));
        }
        finally
        {
            store.Clear();
            Directory.Delete(blocker);
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void AFailedSave_KeepsTheSavedLoginsMark()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        // A folder where the token's temp file goes makes writing a token fail.
        string blocker = path + AtomicFile.TempSuffix;
        var store = new DpapiFileTokenStore(path);
        try
        {
            store.SaveFromBrowserLogin("issued");
            Directory.CreateDirectory(blocker);

            Assert.ThrowsAny<Exception>(() => store.SaveFromBrowserLogin("newer"));

            Assert.Equal("issued", store.Load());
            Assert.True(store.IsFromBrowserLogin("issued"));
        }
        finally
        {
            Directory.Delete(blocker);
            store.Clear();
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void ALockedMark_DoesNotFailAClearOrADifferentLogin()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        var store = new DpapiFileTokenStore(path);
        try
        {
            store.SaveFromBrowserLogin("issued");
            // Readable, but it can't be deleted.
            using (new FileStream(path + ".browser", FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                store.Save("pasted");
                Assert.Equal("pasted", store.Load());
                Assert.False(store.IsFromBrowserLogin("pasted"));

                store.Clear();
                Assert.Null(store.Load());
            }
        }
        finally
        {
            store.Clear();
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void AMarkThatCannotBeReadOrDeleted_StopsAPasteBeforeItIsSaved()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        var store = new DpapiFileTokenStore(path);
        try
        {
            store.SaveFromBrowserLogin("issued");

            using (new FileStream(path + ".browser", FileMode.Open, FileAccess.Read, FileShare.None))
            {
                // The mark could be for this very token, which mustn't be left marked as a browser's.
                Assert.Throws<IOException>(() => store.Save("pasted"));
            }

            Assert.Equal("issued", store.Load());
        }
        finally
        {
            store.Clear();
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void ALockedTokenFileMakesLoadThrowButNotIsLoggedIn()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        var store = new DpapiFileTokenStore(path);
        using var client = new CompanionClient(new Uri("https://bot.example"), store);
        try
        {
            store.Save("super-secret-token");

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                // Load keeps throwing so logout and rejected-token handling see the failure...
                Assert.Throws<IOException>(() => store.Load());

                // ...but a status check must not, or the tray app crashes at startup.
                Assert.False(client.IsLoggedIn);
            }

            Assert.True(client.IsLoggedIn);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    [Trait("Platform", "Windows")]
    public void ClearRemovesATempFileLeftByAnInterruptedSave()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "DPAPI is only supported on Windows.");

        string path = Path.Combine(Path.GetTempPath(), $"bcuk-companion-test-{Guid.NewGuid()}.bin");
        string tempPath = path + ".tmp";
        var store = new DpapiFileTokenStore(path);
        try
        {
            store.Save("super-secret-token");
            File.WriteAllBytes(tempPath, [1, 2, 3]);

            store.Clear();

            Assert.False(File.Exists(path));
            Assert.False(File.Exists(tempPath));
        }
        finally
        {
            File.Delete(path);
            File.Delete(tempPath);
        }
    }
}
#pragma warning restore CA1416
