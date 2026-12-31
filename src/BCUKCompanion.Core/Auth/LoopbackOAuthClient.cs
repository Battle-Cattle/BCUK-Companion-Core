using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace BCUKCompanion.Core.Auth;

/// <summary>
/// Implements Option A from companionappsetupguide.md: the RFC 8252
/// loopback-interception OAuth flow. Spins up a local HTTP listener,
/// hands the caller a URL to open in the user's browser, waits for the
/// bot to redirect back with a one-time code, and exchanges that code for
/// a long-lived bearer token. Uses PKCE (RFC 7636, S256): only this process,
/// which holds the verifier, can exchange the code, even if another local
/// process sees it. A bot that predates PKCE ignores the extra parameters.
/// </summary>
public sealed class LoopbackOAuthClient
{
    private readonly HttpClient _httpClient;
    private readonly Uri _botHost;

    /// <summary>Creates a client that logs in against <paramref name="botHost"/>.</summary>
    /// <param name="httpClient">The client to call the bot's token endpoint with.</param>
    /// <param name="botHost">The bot's base URL.</param>
    public LoopbackOAuthClient(HttpClient httpClient, Uri botHost)
    {
        _httpClient = httpClient;
        _botHost = botHost;
    }

    /// <summary>
    /// Runs the full loopback login flow and returns the issued bearer
    /// token. <paramref name="openBrowser"/> is invoked with the login URL
    /// the caller must open (e.g. via <c>Process.Start</c>).
    /// </summary>
    /// <param name="openBrowser">Opens the given login URL in the user's browser; awaited before the wait for the redirect starts.</param>
    /// <param name="timeout">How long to wait for the bot's redirect; 5 minutes when null.</param>
    /// <param name="cancellationToken">Cancels the login.</param>
    /// <returns>A task whose result is the bearer token the bot issued.</returns>
    public Task<string> LoginAsync(
        Func<Uri, Task> openBrowser,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        => LoginAsync(openBrowser, request: null, timeout, cancellationToken);

    /// <summary>Like <see cref="LoginAsync(Func{Uri, Task}, TimeSpan?, CancellationToken)"/>, also saying which app is logging in and what it asks for.</summary>
    /// <param name="openBrowser">Opens the given login URL in the user's browser.</param>
    /// <param name="request">The app's name, device and permissions; null sends none, which the bot treats as events only.</param>
    /// <param name="timeout">How long to wait for the bot's redirect; 5 minutes when null.</param>
    /// <param name="cancellationToken">Cancels the login.</param>
    /// <returns>A task whose result is the bearer token the bot issued.</returns>
    internal async Task<string> LoginAsync(
        Func<Uri, Task> openBrowser,
        CompanionLoginRequest? request,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        string state = GenerateState();
        string codeVerifier = GenerateState();
        using var listener = new HttpListener();
        int port = LoopbackCallbackListener.StartListenerOnFreePort(listener);
        var redirectUri = new Uri($"http://127.0.0.1:{port}/callback");

        try
        {
            Uri loginUrl = BuildLoginUrl(redirectUri, state, CodeChallenge(codeVerifier), request);
            await openBrowser(loginUrl).ConfigureAwait(false);

            (HttpListenerContext context, string code) = await LoopbackCallbackListener.WaitForCallbackAsync(
                listener, state, timeout ?? TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);

            // Don't tell the browser login succeeded until the code has actually been exchanged
            // for a token — otherwise a later exchange failure leaves the user seeing a false
            // "success" page. Either response is best-effort: a browser tab that's already gone
            // must neither lose an issued token nor replace the exchange's own error.
            string token;
            try
            {
                token = await ExchangeCodeForTokenAsync(code, codeVerifier, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                LoopbackCallbackListener.RespondAndClose(context, 502, "<html><body>Login failed: the app could not complete sign-in. You can close this window.</body></html>");
                throw;
            }

            LoopbackCallbackListener.RespondAndClose(context, 200, "<html><body>Login successful — you can close this window and return to the app.</body></html>");
            return token;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>The bot's companion login URL, carrying the loopback redirect, the OAuth <c>state</c> and the PKCE S256 challenge.</summary>
    /// <param name="redirectUri">The loopback URL the bot redirects back to.</param>
    /// <param name="state">The random OAuth <c>state</c> the redirect must echo.</param>
    /// <param name="codeChallenge">The PKCE S256 challenge derived from the code verifier.</param>
    /// <param name="request">The app's name, device and permissions, or null to send none.</param>
    /// <returns>The absolute <c>/companion/login</c> URL on the bot host, with those values as query parameters.</returns>
    internal Uri BuildLoginUrl(Uri redirectUri, string state, string codeChallenge, CompanionLoginRequest? request = null)
    {
        string query = $"redirect_uri={Uri.EscapeDataString(redirectUri.ToString())}&state={Uri.EscapeDataString(state)}"
            + $"&code_challenge={Uri.EscapeDataString(codeChallenge)}&code_challenge_method=S256"
            + request?.ToQuery();
        return new Uri(_botHost, $"/companion/login?{query}");
    }

    /// <summary>The PKCE S256 challenge for <paramref name="codeVerifier"/>: base64url (no padding) of its SHA-256.</summary>
    /// <param name="codeVerifier">The PKCE code verifier, hashed as ASCII.</param>
    /// <returns>The base64url-encoded SHA-256 of the verifier.</returns>
    internal static string CodeChallenge(string codeVerifier) =>
        Base64Url(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(codeVerifier)));

    /// <summary>Base64url encoding without padding (RFC 4648 §5), as PKCE and the OAuth state use.</summary>
    /// <param name="bytes">The bytes to encode.</param>
    /// <returns>The base64url text, with no trailing <c>=</c> padding.</returns>
    private static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>
    /// 32 random bytes, base64url-encoded (43 characters): used for the OAuth <c>state</c> and as
    /// the PKCE code verifier.
    /// </summary>
    /// <returns>A fresh 43-character base64url string of cryptographically random bytes.</returns>
    internal static string GenerateState()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Base64Url(bytes);
    }

    /// <summary>Exchanges the one-time <paramref name="code"/> and its PKCE <paramref name="codeVerifier"/> for the bearer token.</summary>
    /// <param name="code">The one-time authorization code from the bot's redirect.</param>
    /// <param name="codeVerifier">The PKCE code verifier whose challenge was sent with the login URL.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task whose result is the bearer token from the response's <c>token</c> field.</returns>
    private async Task<string> ExchangeCodeForTokenAsync(string code, string codeVerifier, CancellationToken cancellationToken)
    {
        var requestUri = new Uri(_botHost, "/api/companion/oauth/token");
        using var response = await _httpClient
            .PostAsJsonAsync(requestUri, new { code, code_verifier = codeVerifier }, cancellationToken)
            .ConfigureAwait(false);

        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw ExchangeFailure(body, (int)response.StatusCode);
        }

        return ParseTokenResponse(body);
    }

    /// <summary>Reads the bearer token out of a successful token exchange response.</summary>
    /// <param name="body">The response body, expected to be a JSON object with a string <c>token</c> field.</param>
    /// <returns>The token.</returns>
    /// <exception cref="CompanionAuthException">The body isn't a JSON object, or its token is missing, not a string, or blank.</exception>
    internal static string ParseTokenResponse(string body)
    {
        JsonElement tokenElement;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("token", out JsonElement found))
            {
                throw new CompanionAuthException("Token exchange response did not contain a token.");
            }

            tokenElement = found.Clone();
        }
        catch (JsonException)
        {
            throw new CompanionAuthException("Token exchange response was not valid JSON.");
        }

        if (tokenElement.ValueKind != JsonValueKind.String || tokenElement.GetString() is not { } token || string.IsNullOrWhiteSpace(token))
        {
            // Saving a blank token would look like a login and then fail on the first connect.
            throw new CompanionAuthException("Token exchange returned an empty token.");
        }

        return token;
    }

    /// <summary>The exception for a token exchange the bot answered with a non-success status.</summary>
    /// <param name="body">The response body text.</param>
    /// <param name="statusCode">The response's HTTP status code.</param>
    /// <returns>An exception carrying the body's <c>error</c> string, or a message naming the status when it has none.</returns>
    internal static CompanionAuthException ExchangeFailure(string body, int statusCode)
    {
        string? error = JsonHelpers.TryGetString(body, "error");
        if (error == "key_limit")
        {
            error = "You have too many API keys on the bot. Revoke one on its API Keys page, then log in again.";
        }

        return new CompanionAuthException(error ?? $"Token exchange failed with status {statusCode}.", statusCode);
    }
}
