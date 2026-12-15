using System.Security.Cryptography;
using System.Text;
using MarvinMcp.Marvin;
using MarvinMcp.Tools;

namespace MarvinMcp.Auth;

public sealed record TokenResponse(string AccessToken, string RefreshToken, int ExpiresIn, string Scope);

public sealed record LoginOutcome(string? RedirectUrl, string? Error);

public sealed record AuthorizeQuery(
    string? ResponseType,
    string? ClientId,
    string? RedirectUri,
    string? State,
    string? CodeChallenge,
    string? CodeChallengeMethod,
    string? Resource,
    string? Scope);

public sealed record AuthorizeResult(AuthorizeRequest? Request, string? RedirectUrl, string? Error);

public sealed class OAuthService(
    AppConfig config,
    AuthStore store,
    TokenCipher cipher,
    ClientRegistry clients,
    ICredentialVerifier verifier,
    LoginRequestStore loginRequests,
    TimeProvider time)
{
    private const long AuthCodeLifetimeMs = 60_000;

    public string PublicUrl => config.PublicUrl;

    public async Task<AuthorizeResult> ValidateAuthorizeAsync(AuthorizeQuery query, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(query.ClientId))
        {
            return new AuthorizeResult(null, null, "client_id is required.");
        }
        var client = await clients.ResolveAsync(query.ClientId, ct).ConfigureAwait(false);
        if (client is null)
        {
            return new AuthorizeResult(null, null, "Unknown client.");
        }
        if (string.IsNullOrEmpty(query.RedirectUri) || !client.RedirectUris.Contains(query.RedirectUri, StringComparer.Ordinal))
        {
            return new AuthorizeResult(null, null, "redirect_uri does not match the registered redirect URI.");
        }

        var redirectUri = query.RedirectUri;
        var state = string.IsNullOrEmpty(query.State) ? null : query.State;
        if (query.ResponseType != "code")
        {
            return ErrorRedirect(redirectUri, state, "invalid_request", "response_type must be code.");
        }
        if (!string.IsNullOrEmpty(query.Scope) && query.Scope != "marvin")
        {
            return ErrorRedirect(redirectUri, state, "invalid_scope", "Only the scope marvin is supported.");
        }
        if (!string.Equals(query.Resource, config.McpResourceUrl, StringComparison.Ordinal))
        {
            return ErrorRedirect(redirectUri, state, "invalid_request", $"resource must be {config.McpResourceUrl}.");
        }
        if (string.IsNullOrEmpty(query.CodeChallenge) || query.CodeChallenge.Length is < 43 or > 128)
        {
            return ErrorRedirect(redirectUri, state, "invalid_request", "PKCE code_challenge is required.");
        }
        if (query.CodeChallengeMethod != "S256")
        {
            return ErrorRedirect(redirectUri, state, "invalid_request", "PKCE code_challenge_method must be S256.");
        }

        var request = new AuthorizeRequest(client.ClientId, client.ClientName, redirectUri, state, query.CodeChallenge, query.Resource!, "marvin");
        return new AuthorizeResult(request, null, null);
    }

    public string CreateLogin(AuthorizeRequest request) => loginRequests.Add(request);

    public bool TryGetLogin(string? requestId, out AuthorizeRequest request) => loginRequests.TryGet(requestId, out request);

    public string BuildSuccessRedirect(AuthorizeRequest request, string code) =>
        AppendQuery(request.RedirectUri, new Dictionary<string, string?>
        {
            ["code"] = code,
            ["state"] = request.State,
            ["iss"] = config.PublicUrl,
        });

    public async Task<LoginOutcome> CompleteLoginAsync(
        string requestId,
        string? apiToken,
        string? fullAccessToken,
        string? label,
        CancellationToken ct = default)
    {
        if (!loginRequests.TryGet(requestId, out var request))
        {
            return new LoginOutcome(null, "The login request expired. Start again from your MCP client.");
        }

        var api = apiToken?.Trim() ?? "";
        if (api.Length == 0)
        {
            return new LoginOutcome(null, "Enter the Marvin API token.");
        }
        var full = string.IsNullOrWhiteSpace(fullAccessToken) ? null : fullAccessToken.Trim();
        var connectionLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (connectionLabel is { Length: > 200 })
        {
            return new LoginOutcome(null, "The label must be 200 characters or less.");
        }

        var (apiValid, fullValid) = await verifier.VerifyAsync(api, full, ct).ConfigureAwait(false);
        if (!apiValid)
        {
            return new LoginOutcome(null, "Could not verify the tokens with Marvin. Check them and try again.");
        }
        if (full is not null && !fullValid)
        {
            return new LoginOutcome(null, "Could not verify the tokens with Marvin. Check them and try again.");
        }

        var now = NowMs();
        var grantId = OpaqueTokens.New();
        store.CreateGrant(
            grantId,
            connectionLabel,
            request.ClientId,
            cipher.Encrypt(api),
            full is null ? null : cipher.Encrypt(full),
            now);

        var code = OpaqueTokens.New();
        store.CreateAuthCode(new AuthCodeRecord(
            OpaqueTokens.Hash(code),
            request.ClientId,
            request.RedirectUri,
            request.CodeChallenge,
            request.Resource,
            grantId,
            now + AuthCodeLifetimeMs,
            null));
        loginRequests.Remove(requestId);
        return new LoginOutcome(BuildSuccessRedirect(request, code), null);
    }

    public Task<TokenResponse> ExchangeCodeAsync(
        string? code,
        string? redirectUri,
        string? clientId,
        string? codeVerifier,
        string? resource,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(code)
            || string.IsNullOrEmpty(redirectUri)
            || string.IsNullOrEmpty(clientId)
            || string.IsNullOrEmpty(codeVerifier)
            || string.IsNullOrEmpty(resource))
        {
            throw new OAuthException("invalid_request", "code, redirect_uri, client_id, code_verifier, and resource are required.");
        }

        var now = NowMs();
        var hash = OpaqueTokens.Hash(code);
        var record = store.GetAuthCode(hash) ?? throw InvalidGrant("The authorization code is not valid.");
        if (record.UsedAt is not null)
        {
            store.RevokeIssuedByCode(hash, now);
            throw InvalidGrant("The authorization code was already used.");
        }
        if (record.ExpiresAt <= now)
        {
            throw InvalidGrant("The authorization code has expired.");
        }
        if (!string.Equals(record.ClientId, clientId, StringComparison.Ordinal)
            || !string.Equals(record.RedirectUri, redirectUri, StringComparison.Ordinal)
            || !string.Equals(record.Resource, resource, StringComparison.Ordinal)
            || !string.Equals(resource, config.McpResourceUrl, StringComparison.Ordinal)
            || !Pkce.Verify(codeVerifier, record.CodeChallenge))
        {
            throw InvalidGrant("The authorization code request does not match.");
        }
        var grant = store.GetGrant(record.GrantId);
        if (grant is null || grant.RevokedAt is not null)
        {
            throw InvalidGrant("The connection is no longer active.");
        }
        if (!store.TryMarkAuthCodeUsed(hash, now))
        {
            store.RevokeIssuedByCode(hash, now);
            throw InvalidGrant("The authorization code was already used.");
        }
        return Task.FromResult(IssueTokens(record.GrantId, record.ClientId, hash, now));
    }

    public Task<TokenResponse> RefreshAsync(string? refreshToken, string? clientId, string? resource, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(refreshToken) || string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(resource))
        {
            throw new OAuthException("invalid_request", "refresh_token, client_id, and resource are required.");
        }

        var now = NowMs();
        var hash = OpaqueTokens.Hash(refreshToken);
        var record = store.GetRefreshToken(hash) ?? throw InvalidGrant("The refresh token is not valid.");
        if (record.RotatedAt is not null)
        {
            store.RevokeGrant(record.GrantId, now);
            throw InvalidGrant("The refresh token was already used. The connection is revoked.");
        }
        if (record.RevokedAt is not null || record.ExpiresAt <= now)
        {
            throw InvalidGrant("The refresh token is no longer valid.");
        }
        if (!string.Equals(record.ClientId, clientId, StringComparison.Ordinal)
            || !string.Equals(resource, config.McpResourceUrl, StringComparison.Ordinal))
        {
            throw InvalidGrant("The refresh request does not match.");
        }
        var grant = store.GetGrant(record.GrantId);
        if (grant is null || grant.RevokedAt is not null)
        {
            throw InvalidGrant("The connection is no longer active.");
        }
        if (!store.MarkRefreshRotated(hash, now))
        {
            store.RevokeGrant(record.GrantId, now);
            throw InvalidGrant("The refresh token was already used. The connection is revoked.");
        }
        return Task.FromResult(IssueTokens(record.GrantId, record.ClientId, null, now));
    }

    public void Revoke(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            throw new OAuthException("invalid_request", "token is required.");
        }
        var now = NowMs();
        var hash = OpaqueTokens.Hash(token);
        if (store.GetAccessToken(hash) is not null)
        {
            store.RevokeAccessToken(hash, now);
            return;
        }
        if (store.GetRefreshToken(hash) is { } refresh)
        {
            store.RevokeGrant(refresh.GrantId, now);
        }
    }

    public ConnectionContext? Authenticate(string token)
    {
        var now = NowMs();
        var access = store.GetAccessToken(OpaqueTokens.Hash(token));
        if (access is null || access.RevokedAt is not null || access.ExpiresAt <= now)
        {
            return null;
        }
        var grant = store.GetGrant(access.GrantId);
        if (grant is null || grant.RevokedAt is not null)
        {
            return null;
        }
        try
        {
            var apiToken = cipher.Decrypt(grant.ApiTokenEncrypted);
            var fullToken = grant.FullTokenEncrypted is null ? null : cipher.Decrypt(grant.FullTokenEncrypted);
            return new ConnectionContext(grant.Id, new ConnectionTokens(apiToken, fullToken));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private TokenResponse IssueTokens(string grantId, string clientId, string? codeHash, long now)
    {
        var access = OpaqueTokens.New();
        var refresh = OpaqueTokens.New();
        store.AddAccessToken(
            OpaqueTokens.Hash(access),
            grantId,
            clientId,
            codeHash,
            now + (long)config.AccessTokenLifetime.TotalMilliseconds);
        store.AddRefreshToken(
            OpaqueTokens.Hash(refresh),
            grantId,
            clientId,
            codeHash,
            now + (long)config.RefreshTokenLifetime.TotalMilliseconds);
        return new TokenResponse(access, refresh, (int)config.AccessTokenLifetime.TotalSeconds, "marvin");
    }

    private AuthorizeResult ErrorRedirect(string redirectUri, string? state, string error, string description) =>
        new(null, AppendQuery(redirectUri, new Dictionary<string, string?>
        {
            ["error"] = error,
            ["error_description"] = description,
            ["state"] = state,
            ["iss"] = config.PublicUrl,
        }), description);

    private static OAuthException InvalidGrant(string description) => new("invalid_grant", description);

    private long NowMs() => time.GetUtcNow().ToUnixTimeMilliseconds();

    private static string AppendQuery(string uri, IReadOnlyDictionary<string, string?> values)
    {
        var builder = new UriBuilder(uri);
        var parts = new List<string>();
        var existing = builder.Query.TrimStart('?');
        if (existing.Length > 0)
        {
            parts.Add(existing);
        }
        foreach (var (key, value) in values)
        {
            if (value is not null)
            {
                parts.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
            }
        }
        builder.Query = string.Join("&", parts);
        return builder.Uri.AbsoluteUri;
    }
}
