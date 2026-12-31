using BCUKCompanion.Core.Tokens;

namespace BCUKCompanion.Core.Tests;

internal sealed class FakeTokenStore : ITokenStore
{
    private string? _token;
    private string? _browserToken;

    public string? Load() => _token;

    public void Save(string token) => (_token, _browserToken) = (token, null);

    public void SaveFromBrowserLogin(string token) => (_token, _browserToken) = (token, token);

    public bool IsFromBrowserLogin(string token) => token == _browserToken;

    public void Clear() => _token = null;
}
