using System.Net;
using System.Text;
using MarvinMcp.Auth;
using Microsoft.AspNetCore.WebUtilities;

namespace MarvinMcp.Tests;

public sealed class OAuthServiceTests
{
    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string RedirectUri = "https://client.test/callback";

    private static string QueryValue(string url, string name) =>
        QueryHelpers.ParseQuery(new Uri(url).Query)[name].ToString();

    private static async Task<(AuthorizeRequest Request, string RequestId)> StartLoginAsync(OAuthHarness h)
    {
        var result = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", "client-1", RedirectUri, "state-1", Pkce.Challenge(Verifier), "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.NotNull(result.Request);
        return (result.Request!, h.Service.CreateLogin(result.Request!));
    }

    private static async Task<TokenResponse> LoginAndExchangeAsync(OAuthHarness h, string? fullToken = null)
    {
        var (_, requestId) = await StartLoginAsync(h);
        var outcome = await h.Service.CompleteLoginAsync(requestId, "api-token", fullToken, "laptop");
        Assert.Null(outcome.Error);
        var code = QueryValue(outcome.RedirectUrl!, "code");
        return await h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, h.Config.McpResourceUrl);
    }

    [Fact]
    public void MetadataDocuments_HaveExpectedValues()
    {
        var config = TestConfig.Create();
        var resource = OAuthDocuments.ProtectedResource(config);
        Assert.Equal("https://marvin.test/mcp", resource["resource"]);
        Assert.Equal(["https://marvin.test"], (string[])resource["authorization_servers"]!);
        Assert.Equal(["marvin"], (string[])resource["scopes_supported"]!);

        var server = OAuthDocuments.AuthorizationServer(config);
        Assert.Equal("https://marvin.test", server["issuer"]);
        Assert.Equal("https://marvin.test/oauth/authorize", server["authorization_endpoint"]);
        Assert.Equal("https://marvin.test/oauth/token", server["token_endpoint"]);
        Assert.Equal("https://marvin.test/oauth/register", server["registration_endpoint"]);
        Assert.Equal("https://marvin.test/oauth/revoke", server["revocation_endpoint"]);
        Assert.Equal(["code"], (string[])server["response_types_supported"]!);
        Assert.Equal(["authorization_code", "refresh_token"], (string[])server["grant_types_supported"]!);
        Assert.Equal(["S256"], (string[])server["code_challenge_methods_supported"]!);
        Assert.Equal(["none"], (string[])server["token_endpoint_auth_methods_supported"]!);
        Assert.Equal(true, server["client_id_metadata_document_supported"]);
        Assert.Equal(true, server["authorization_response_iss_parameter_supported"]);
    }

    [Fact]
    public async Task ValidateAuthorize_Success_KeepsClientAndState()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (request, _) = await StartLoginAsync(h);
        Assert.Equal("client-1", request.ClientId);
        Assert.Equal("Test Client", request.ClientName);
        Assert.Equal(RedirectUri, request.RedirectUri);
        Assert.Equal("state-1", request.State);
        Assert.Equal("marvin", request.Scope);
    }

    [Fact]
    public async Task ValidateAuthorize_UnknownClientOrRedirect_ReturnsErrorWithoutRedirect()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();

        var unknown = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", "nope", RedirectUri, "state-1", Pkce.Challenge(Verifier), "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.Null(unknown.Request);
        Assert.Null(unknown.RedirectUrl);
        Assert.Equal("Unknown client.", unknown.Error);

        var wrongRedirect = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", "client-1", "https://evil.test/callback", "state-1", Pkce.Challenge(Verifier), "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.Null(wrongRedirect.Request);
        Assert.Null(wrongRedirect.RedirectUrl);
        Assert.NotNull(wrongRedirect.Error);
    }

    [Fact]
    public async Task ValidateAuthorize_RedirectUriMustMatchExactly()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var result = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", "client-1", RedirectUri + "/", "state-1", Pkce.Challenge(Verifier), "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.Null(result.Request);
        Assert.Null(result.RedirectUrl);
    }

    [Theory]
    [InlineData("token", "marvin", "S256", "invalid_request")]
    [InlineData("code", "other", "S256", "invalid_scope")]
    [InlineData("code", "marvin", "plain", "invalid_request")]
    public async Task ValidateAuthorize_RedirectableErrors(string responseType, string scope, string method, string expectedError)
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var result = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            responseType, "client-1", RedirectUri, "state-1", Pkce.Challenge(Verifier), method, h.Config.McpResourceUrl, scope));
        Assert.Null(result.Request);
        Assert.NotNull(result.RedirectUrl);
        Assert.Equal(expectedError, QueryValue(result.RedirectUrl!, "error"));
        Assert.Equal("state-1", QueryValue(result.RedirectUrl!, "state"));
        Assert.Equal("https://marvin.test", QueryValue(result.RedirectUrl!, "iss"));
    }

    [Fact]
    public async Task ValidateAuthorize_RejectsWrongResourceAndMissingChallenge()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();

        var wrongResource = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", "client-1", RedirectUri, null, Pkce.Challenge(Verifier), "S256", "https://other.test/mcp", "marvin"));
        Assert.Equal("invalid_request", QueryValue(wrongResource.RedirectUrl!, "error"));

        var noChallenge = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", "client-1", RedirectUri, null, null, "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.Equal("invalid_request", QueryValue(noChallenge.RedirectUrl!, "error"));
    }

    [Fact]
    public async Task Login_RejectsBadKeys_AndKeepsRequestForRetry()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (_, requestId) = await StartLoginAsync(h);

        h.Verifier.ApiValid = false;
        var outcome = await h.Service.CompleteLoginAsync(requestId, "bad-token", null, null);
        Assert.Null(outcome.RedirectUrl);
        Assert.Contains("API token", outcome.Error);
        Assert.Empty(h.Store.ListConnections());
        Assert.True(h.Logins.TryGet(requestId, out _));

        h.Verifier.ApiValid = true;
        h.Verifier.FullValid = false;
        var fullOutcome = await h.Service.CompleteLoginAsync(requestId, "api-token", "bad-full", null);
        Assert.Null(fullOutcome.RedirectUrl);
        Assert.Contains("full access token", fullOutcome.Error);
        Assert.Empty(h.Store.ListConnections());
    }

    [Fact]
    public async Task Login_CreatesConnectionWithEncryptedTokens_AndRedirectsWithCode()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (_, requestId) = await StartLoginAsync(h);

        var outcome = await h.Service.CompleteLoginAsync(requestId, "api-token", "full-token", "laptop");
        Assert.Null(outcome.Error);
        Assert.NotNull(outcome.RedirectUrl);
        Assert.StartsWith(RedirectUri + "?", outcome.RedirectUrl);
        Assert.Equal("state-1", QueryValue(outcome.RedirectUrl!, "state"));
        Assert.Equal("https://marvin.test", QueryValue(outcome.RedirectUrl!, "iss"));
        Assert.False(string.IsNullOrEmpty(QueryValue(outcome.RedirectUrl!, "code")));
        Assert.False(h.Logins.TryGet(requestId, out _));

        var connection = Assert.Single(h.Store.ListConnections());
        Assert.Equal("laptop", connection.Label);
        Assert.Equal("Test Client", connection.ClientName);
        Assert.True(connection.HasFullToken);
        var grant = h.Store.GetGrant(connection.Id)!;
        Assert.DoesNotContain("api-token", Encoding.UTF8.GetString(grant.ApiTokenEncrypted));
        Assert.DoesNotContain("full-token", Encoding.UTF8.GetString(grant.FullTokenEncrypted!));
        Assert.Equal(("api-token", "full-token"), h.Verifier.Calls[0]);
    }

    [Fact]
    public async Task Login_WithoutFullToken_Succeeds()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (_, requestId) = await StartLoginAsync(h);
        var outcome = await h.Service.CompleteLoginAsync(requestId, "api-token", "", null);
        Assert.Null(outcome.Error);
        var connection = Assert.Single(h.Store.ListConnections());
        Assert.False(connection.HasFullToken);
    }

    [Fact]
    public async Task ExchangeCode_ReturnsTokensAndStoresOnlyHashes()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var tokens = await LoginAndExchangeAsync(h, "full-token");

        Assert.Equal("marvin", tokens.Scope);
        Assert.Equal(3600, tokens.ExpiresIn);
        Assert.NotEqual(tokens.AccessToken, tokens.RefreshToken);
        Assert.NotEqual(tokens.AccessToken, OpaqueTokens.Hash(tokens.AccessToken));
        Assert.NotNull(h.Store.GetAccessToken(OpaqueTokens.Hash(tokens.AccessToken)));
        Assert.Null(h.Store.GetAccessToken(tokens.AccessToken));

        var connection = h.Service.Authenticate(tokens.AccessToken);
        Assert.NotNull(connection);
        Assert.Equal("api-token", connection!.Tokens.ApiToken);
        Assert.Equal("full-token", connection.Tokens.FullAccessToken);
    }

    [Fact]
    public async Task ExchangeCode_RejectsWrongBindings_AndCodeStillWorksAfterBadPkce()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (_, requestId) = await StartLoginAsync(h);
        var outcome = await h.Service.CompleteLoginAsync(requestId, "api-token", null, null);
        var code = QueryValue(outcome.RedirectUrl!, "code");

        await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", "wrong-verifier-that-is-long-enough-1234567890", h.Config.McpResourceUrl));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, "https://client.test/other", "client-1", Verifier, h.Config.McpResourceUrl));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, RedirectUri, "client-2", Verifier, h.Config.McpResourceUrl));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, "https://other.test/mcp"));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, "marvin"));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(null, RedirectUri, "client-1", Verifier, h.Config.McpResourceUrl));

        var tokens = await h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, h.Config.McpResourceUrl);
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken));
    }

    [Fact]
    public async Task ExchangeCode_ExpiredCodeFails()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (_, requestId) = await StartLoginAsync(h);
        var outcome = await h.Service.CompleteLoginAsync(requestId, "api-token", null, null);
        var code = QueryValue(outcome.RedirectUrl!, "code");

        h.Time.Advance(TimeSpan.FromSeconds(61));
        var error = await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, h.Config.McpResourceUrl));
        Assert.Equal("invalid_grant", error.Error);
    }

    [Fact]
    public async Task ExchangeCode_ReuseRevokesIssuedTokens()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var (_, requestId) = await StartLoginAsync(h);
        var outcome = await h.Service.CompleteLoginAsync(requestId, "api-token", null, null);
        var code = QueryValue(outcome.RedirectUrl!, "code");
        var issued = await h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, h.Config.McpResourceUrl);

        var reuse = await Assert.ThrowsAsync<OAuthException>(() => h.Service.ExchangeCodeAsync(code, RedirectUri, "client-1", Verifier, h.Config.McpResourceUrl));
        Assert.Equal("invalid_grant", reuse.Error);
        Assert.Null(h.Service.Authenticate(issued.AccessToken));
        Assert.NotNull(h.Store.GetRefreshToken(OpaqueTokens.Hash(issued.RefreshToken))!.RevokedAt);
    }

    [Fact]
    public async Task Refresh_RotatesTokens_AndReuseRevokesConnection()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var first = await LoginAndExchangeAsync(h);

        var second = await h.Service.RefreshAsync(first.RefreshToken, "client-1", h.Config.McpResourceUrl);
        Assert.NotEqual(first.AccessToken, second.AccessToken);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.NotNull(h.Service.Authenticate(second.AccessToken));

        var reuse = await Assert.ThrowsAsync<OAuthException>(() => h.Service.RefreshAsync(first.RefreshToken, "client-1", h.Config.McpResourceUrl));
        Assert.Equal("invalid_grant", reuse.Error);
        Assert.Null(h.Service.Authenticate(second.AccessToken));
        Assert.NotNull(h.Service.Authenticate(first.AccessToken) is null ? new object() : null);
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.RefreshAsync(second.RefreshToken, "client-1", h.Config.McpResourceUrl));
    }

    [Fact]
    public async Task Refresh_RejectsWrongClientOrResource()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var tokens = await LoginAndExchangeAsync(h);

        await Assert.ThrowsAsync<OAuthException>(() => h.Service.RefreshAsync(tokens.RefreshToken, "client-2", h.Config.McpResourceUrl));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.RefreshAsync(tokens.RefreshToken, "client-1", "https://other.test/mcp"));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.RefreshAsync(null, "client-1", h.Config.McpResourceUrl));

        var refreshed = await h.Service.RefreshAsync(tokens.RefreshToken, "client-1", h.Config.McpResourceUrl);
        Assert.NotNull(h.Service.Authenticate(refreshed.AccessToken));
    }

    [Fact]
    public async Task Revoke_AccessToken_LeavesRefreshWorking()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var tokens = await LoginAndExchangeAsync(h);

        h.Service.Revoke(tokens.AccessToken);
        Assert.Null(h.Service.Authenticate(tokens.AccessToken));

        var refreshed = await h.Service.RefreshAsync(tokens.RefreshToken, "client-1", h.Config.McpResourceUrl);
        Assert.NotNull(h.Service.Authenticate(refreshed.AccessToken));
    }

    [Fact]
    public async Task Revoke_RefreshToken_RevokesConnection()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var tokens = await LoginAndExchangeAsync(h);

        h.Service.Revoke(tokens.RefreshToken);
        Assert.Null(h.Service.Authenticate(tokens.AccessToken));
        await Assert.ThrowsAsync<OAuthException>(() => h.Service.RefreshAsync(tokens.RefreshToken, "client-1", h.Config.McpResourceUrl));
        Assert.True(Assert.Single(h.Store.ListConnections()).Revoked);
    }

    [Fact]
    public async Task Revoke_UnknownToken_IsIgnored()
    {
        using var h = OAuthHarness.Create();
        h.Service.Revoke("not-a-token");
        Assert.Throws<OAuthException>(() => h.Service.Revoke(null));
    }

    [Fact]
    public async Task Authenticate_ExpiredOrUnknownTokenReturnsNull()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var tokens = await LoginAndExchangeAsync(h);

        Assert.Null(h.Service.Authenticate("unknown"));
        h.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Null(h.Service.Authenticate(tokens.AccessToken));
    }

    [Fact]
    public async Task ValidateAuthorize_MetadataClient_Works()
    {
        const string clientId = "https://client.example/app.json";
        using var h = OAuthHarness.Create((request, _) =>
            request.RequestUri!.AbsoluteUri == clientId
                ? Http.Json($$"""{"client_id":"{{clientId}}","client_name":"Metadata Client","redirect_uris":["https://client.example/cb"]}""")
                : Http.Error(HttpStatusCode.NotFound));
        var result = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", clientId, "https://client.example/cb", null, Pkce.Challenge(Verifier), "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.NotNull(result.Request);
        Assert.Equal("Metadata Client", result.Request!.ClientName);

        var mismatch = await h.Service.ValidateAuthorizeAsync(new AuthorizeQuery(
            "code", clientId, "https://client.example/other", null, Pkce.Challenge(Verifier), "S256", h.Config.McpResourceUrl, "marvin"));
        Assert.Null(mismatch.Request);
        Assert.Null(mismatch.RedirectUrl);
    }

    [Fact]
    public void LoginAttemptLimiter_LimitsPerIpAndGlobally()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(TestConfig.Noon);
        var limiter = new LoginAttemptLimiter(time);
        for (var i = 0; i < 5; i++)
        {
            Assert.True(limiter.TryAcquire("1.2.3.4", out _));
        }
        Assert.False(limiter.TryAcquire("1.2.3.4", out var retryAfter));
        Assert.True(retryAfter > TimeSpan.Zero);
        Assert.True(limiter.TryAcquire("5.6.7.8", out _));

        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(limiter.TryAcquire("1.2.3.4", out _));

        for (var i = 0; i < 29; i++)
        {
            Assert.True(limiter.TryAcquire($"ip-{i}", out _));
        }
        Assert.False(limiter.TryAcquire("one-more", out _));
    }

    [Fact]
    public void LoginRequestStore_ExpiresAfterTenMinutes()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(TestConfig.Noon);
        var store = new LoginRequestStore(time);
        var request = new AuthorizeRequest("c", "Client", "https://client.test/cb", null, "challenge", "https://marvin.test/mcp", "marvin");
        var id = store.Add(request);
        Assert.True(store.TryGet(id, out var stored));
        Assert.Equal("c", stored.ClientId);

        time.Advance(TimeSpan.FromMinutes(11));
        Assert.False(store.TryGet(id, out _));

        var second = store.Add(request);
        store.Remove(second);
        Assert.False(store.TryGet(second, out _));
    }
}
