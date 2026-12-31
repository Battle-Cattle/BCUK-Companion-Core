using BCUKCompanion.Core.Tokens;
using Xunit;

namespace BCUKCompanion.Core.Tests;

public sealed class ITokenStoreTests
{
    /// <summary>A store that keeps both of the interface's default members.</summary>
    private sealed class PlainStore : ITokenStore
    {
        private string? _token;

        public string? Load() => _token;

        public void Save(string token) => _token = token;

        public void Clear() => _token = null;
    }

    [Fact]
    public void ByDefault_ABrowserLoginsTokenIsSaved_ButNotRememberedAsOne()
    {
        ITokenStore store = new PlainStore();

        store.SaveFromBrowserLogin("issued");

        Assert.Equal("issued", store.Load());
        Assert.False(store.IsFromBrowserLogin("issued"));
    }
}
