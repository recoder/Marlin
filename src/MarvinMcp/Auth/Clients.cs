using System.Text.Json;
using MarvinMcp.Marvin;

namespace MarvinMcp.Auth;

public sealed class OAuthException(string error, string description, int statusCode = 400) : Exception(description)
{
    public string Error { get; } = error;
    public string Description { get; } = description;
    public int StatusCode { get; } = statusCode;
}

public static class RedirectUris
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2000)
        {
            return false;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
        {
            return false;
        }
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }
        return uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }
}

public static class ClientRegistration
{
    public static ClientRecord Validate(JsonElement body, long nowMs, Func<string> newId)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new OAuthException("invalid_client_metadata", "The registration body must be a JSON object.");
        }
        var name = JsonRead.Str(body, "client_name")?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200)
        {
            throw new OAuthException("invalid_client_metadata", "client_name is required and must be 200 characters or less.");
        }
        if (body.TryGetProperty("token_endpoint_auth_method", out var method)
            && method.ValueKind == JsonValueKind.String
            && method.GetString() is not (null or "none"))
        {
            throw new OAuthException("invalid_client_metadata", "Only public clients are supported. token_endpoint_auth_method must be \"none\".");
        }
        if (!body.TryGetProperty("redirect_uris", out var urisElement) || urisElement.ValueKind != JsonValueKind.Array)
        {
            throw new OAuthException("invalid_client_metadata", "redirect_uris must be a JSON array.");
        }
        var uris = new List<string>();
        foreach (var item in urisElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !RedirectUris.IsValid(item.GetString()))
            {
                throw new OAuthException("invalid_client_metadata", "Each redirect URI must be an absolute https:// URL, or http:// on localhost.");
            }
            var uri = item.GetString()!;
            if (!uris.Contains(uri, StringComparer.Ordinal))
            {
                uris.Add(uri);
            }
        }
        if (uris.Count is 0 or > 10)
        {
            throw new OAuthException("invalid_client_metadata", "Give between 1 and 10 redirect URIs.");
        }
        return new ClientRecord(newId(), name, uris, "dynamic", nowMs);
    }
}

/// <summary>Resolves OAuth clients: registered public clients and Client ID Metadata Documents.</summary>
public sealed class ClientRegistry(
    IHttpClientFactory httpFactory,
    AuthStore store,
    TimeProvider time,
    ILogger<ClientRegistry> logger)
{
    private readonly Dictionary<string, (DateTimeOffset ExpiresAt, ClientRecord Client)> _cache = [];
    private readonly Lock _lock = new();

    public async Task<ClientRecord?> ResolveAsync(string clientId, CancellationToken ct = default)
    {
        if (!clientId.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return store.GetClient(clientId);
        }

        lock (_lock)
        {
            if (_cache.TryGetValue(clientId, out var hit) && hit.ExpiresAt > time.GetUtcNow())
            {
                return hit.Client;
            }
        }

        var (client, expiresAt) = await FetchAsync(clientId, ct).ConfigureAwait(false);
        if (client is null)
        {
            return null;
        }
        store.UpsertClient(client);
        if (expiresAt > time.GetUtcNow())
        {
            lock (_lock)
            {
                _cache[clientId] = (expiresAt, client);
            }
        }
        return client;
    }

    private async Task<(ClientRecord? Client, DateTimeOffset ExpiresAt)> FetchAsync(string clientId, CancellationToken ct)
    {
        try
        {
            var http = httpFactory.CreateClient("oauth");
            http.Timeout = TimeSpan.FromSeconds(10);
            using var response = await http.GetAsync(clientId, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode
                || response.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/oauth-authz-req+jwt"))
            {
                return (null, default);
            }
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (text.Length > 65_536)
            {
                return (null, default);
            }
            var expiresAt = CacheExpiry(response, time.GetUtcNow());
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, default);
            }
            if (!string.Equals(JsonRead.Str(root, "client_id"), clientId, StringComparison.Ordinal))
            {
                return (null, default);
            }
            var name = JsonRead.Str(root, "client_name")?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 200)
            {
                return (null, default);
            }
            if (!root.TryGetProperty("redirect_uris", out var urisElement) || urisElement.ValueKind != JsonValueKind.Array)
            {
                return (null, default);
            }
            var uris = new List<string>();
            foreach (var item in urisElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !RedirectUris.IsValid(item.GetString()))
                {
                    return (null, default);
                }
                var uri = item.GetString()!;
                if (!uris.Contains(uri, StringComparer.Ordinal))
                {
                    uris.Add(uri);
                }
            }
            if (uris.Count is 0 or > 10)
            {
                return (null, default);
            }
            var client = new ClientRecord(clientId, name, uris, "metadata_document", time.GetUtcNow().ToUnixTimeMilliseconds());
            return (client, expiresAt);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Client metadata document fetch failed for {ClientId}: {Error}", clientId, ex.GetType().Name);
            return (null, default);
        }
    }

    private static DateTimeOffset CacheExpiry(HttpResponseMessage response, DateTimeOffset now)
    {
        var cacheControl = response.Headers.CacheControl;
        if (cacheControl is not null)
        {
            if (cacheControl.NoStore || cacheControl.NoCache)
            {
                return now;
            }
            if (cacheControl.MaxAge is { } maxAge)
            {
                return now + TimeSpan.FromSeconds(Math.Clamp(maxAge.TotalSeconds, 0, 86_400));
            }
        }
        return now + TimeSpan.FromSeconds(300);
    }
}
