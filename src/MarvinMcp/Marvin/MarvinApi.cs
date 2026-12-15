using System.Net;
using System.Text;
using System.Text.Json;

namespace MarvinMcp.Marvin;

public sealed record ConnectionTokens(string ApiToken, string? FullAccessToken);

public enum TokenKind
{
    Limited,
    Full,
}

/// <summary>Typed Marvin HTTP client. Handles auth headers, rate limiting, caching, and error mapping.</summary>
public sealed class MarvinApi(
    HttpClient http,
    AppConfig config,
    ConnectionTokens tokens,
    MarvinScheduler scheduler,
    SingleFlightCache cache)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<bool> TestAsync(CancellationToken ct = default) => TestCoreAsync(ct);

    public async Task<JsonElement> GetTodayAsync(string date, CancellationToken ct = default) =>
        await GetArrayAsync($"todayItems?date={Escape(date)}", ct).ConfigureAwait(false);

    public async Task<JsonElement> GetDueAsync(string by, CancellationToken ct = default) =>
        await GetArrayAsync($"dueItems?by={Escape(by)}", ct).ConfigureAwait(false);

    public async Task<JsonElement> GetCompletedAsync(string date, CancellationToken ct = default) =>
        await GetArrayAsync($"doneItems?date={Escape(date)}", ct).ConfigureAwait(false);

    public async Task<JsonElement> GetChildrenAsync(string parentId, CancellationToken ct = default) =>
        await GetArrayAsync($"children?parentId={Escape(parentId)}", ct).ConfigureAwait(false);

    public Task<JsonElement> GetCategoriesAsync(CancellationToken ct = default) =>
        cache.GetOrCreateAsync("categories", config.MarvinCacheTtl, token => GetArrayAsync("categories", token), ct);

    public Task<JsonElement> GetLabelsAsync(CancellationToken ct = default) =>
        cache.GetOrCreateAsync("labels", config.MarvinCacheTtl, token => GetArrayAsync("labels", token), ct);

    public Task<JsonElement> GetGoalsAsync(CancellationToken ct = default) =>
        cache.GetOrCreateAsync("goals", config.MarvinCacheTtl, token => GetArrayAsync("goals", token), ct);

    public async Task<JsonElement> GetTimeBlocksAsync(string date, CancellationToken ct = default) =>
        await GetArrayAsync($"todayTimeBlocks?date={Escape(date)}", ct).ConfigureAwait(false);

    public async Task<JsonElement?> GetTrackedItemAsync(CancellationToken ct = default)
    {
        var body = await SendAsync(HttpMethod.Get, "trackedItem", null, TokenKind.Limited, mayWrite: false, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }
        var element = Parse(body, "trackedItem");
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        return element.ValueKind == JsonValueKind.Object && !element.EnumerateObject().Any() ? null : element;
    }

    public async Task<JsonElement> GetTrackInfoAsync(object body, CancellationToken ct = default)
    {
        var text = await SendAsync(HttpMethod.Post, "tracks", body, TokenKind.Limited, mayWrite: false, ct).ConfigureAwait(false);
        return Parse(text, "tracks");
    }

    public async Task<JsonElement> GetDocAsync(string id, CancellationToken ct = default)
    {
        var body = await SendAsync(HttpMethod.Get, $"doc?id={Escape(id)}", null, TokenKind.Full, mayWrite: false, ct).ConfigureAwait(false);
        var element = Parse(body, "doc");
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.String)
        {
            throw ToolErrors.NotFound($"Document '{id}' was not found.");
        }
        return element;
    }

    /// <summary>Reads a settings document value with the full access token. Null when it is missing.</summary>
    public async Task<JsonElement?> GetSettingAsync(string key, CancellationToken ct = default)
    {
        var body = await SendAsync(HttpMethod.Get, $"doc?id={Escape(key)}", null, TokenKind.Full, mayWrite: false, ct).ConfigureAwait(false);
        var element = Parse(body, "doc");
        if (element.ValueKind != JsonValueKind.Object || element.TryGetProperty("error", out _))
        {
            return null;
        }
        return element;
    }

    public async Task<string?> AddTaskAsync(IReadOnlyDictionary<string, object?> task, CancellationToken ct = default)
    {
        var body = await SendAsync(HttpMethod.Post, "addTask", task, TokenKind.Limited, mayWrite: true, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("_id", out var id)
                && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task MarkDoneAsync(string itemId, int timeZoneOffsetMinutes, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["itemId"] = itemId,
            ["timeZoneOffset"] = timeZoneOffsetMinutes,
        };
        try
        {
            await SendAsync(HttpMethod.Post, "markDone", body, TokenKind.Limited, mayWrite: true, ct).ConfigureAwait(false);
        }
        catch (ToolException ex) when (ex.Code == "invalid_request")
        {
            throw new ToolException("invalid_request", "complete_task works on tasks only. Marvin rejected the request.");
        }
    }

    private async Task<bool> TestCoreAsync(CancellationToken ct)
    {
        try
        {
            var body = await SendAsync(HttpMethod.Post, "test", null, TokenKind.Limited, mayWrite: false, ct).ConfigureAwait(false);
            return body.Trim().Equals("OK", StringComparison.OrdinalIgnoreCase);
        }
        catch (ToolException ex) when (ex.Code == "marvin_auth_failed")
        {
            return false;
        }
    }

    private async Task<JsonElement> GetArrayAsync(string path, CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Get, path, null, TokenKind.Limited, mayWrite: false, ct).ConfigureAwait(false);
        return Parse(body, path);
    }

    private static JsonElement Parse(string body, string path)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return default;
        }
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw ToolErrors.Upstream($"Marvin returned an unreadable response for {path.Split('?')[0]}.");
        }
    }

    private async Task<string> SendAsync(HttpMethod method, string path, object? body, TokenKind kind, bool mayWrite, CancellationToken ct)
    {
        var endpoint = path.Split('?')[0];
        var attempt = 0;
        while (true)
        {
            try
            {
                using var lease = await scheduler.AcquireAsync(ct).ConfigureAwait(false);
                using var request = BuildRequest(method, path, body, kind);
                using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
                var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    return responseBody;
                }
                if ((int)response.StatusCode >= 500 && method == HttpMethod.Get && attempt == 0)
                {
                    attempt++;
                    continue;
                }
                throw MapError(response.StatusCode, responseBody, kind);
            }
            catch (MarvinRateLimitException ex)
            {
                throw new ToolException("rate_limited", ex.Message);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw ToolErrors.UpstreamUnreachable(endpoint, mayWrite);
            }
            catch (HttpRequestException)
            {
                throw ToolErrors.UpstreamUnreachable(endpoint, mayWrite);
            }
        }
    }

    private HttpRequestMessage BuildRequest(HttpMethod method, string path, object? body, TokenKind kind)
    {
        var request = new HttpRequestMessage(method, $"{config.MarvinBaseUrl}/{path}");
        request.Headers.TryAddWithoutValidation("X-Auto-Complete", "false");
        if (kind == TokenKind.Full)
        {
            if (string.IsNullOrEmpty(tokens.FullAccessToken))
            {
                throw ToolErrors.FullAccessRequired();
            }
            request.Headers.TryAddWithoutValidation("X-Full-Access-Token", tokens.FullAccessToken);
        }
        else
        {
            request.Headers.TryAddWithoutValidation("X-API-Token", tokens.ApiToken);
        }

        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, body.GetType(), JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return request;
    }

    private ToolException MapError(HttpStatusCode status, string body, TokenKind kind)
    {
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            var which = kind == TokenKind.Full ? "full access token" : "API token";
            return new ToolException("marvin_auth_failed", $"Marvin rejected the {which}. Log in again with a valid token.");
        }
        if (status == HttpStatusCode.BadRequest)
        {
            return new ToolException("invalid_request", $"Marvin rejected the request: {MarvinMessage(body)}");
        }
        if (status == HttpStatusCode.NotFound)
        {
            return ToolErrors.NotFound("Marvin could not find that item.");
        }
        if (status == HttpStatusCode.TooManyRequests)
        {
            return new ToolException("rate_limited", "Marvin answered 429 (too many requests). Wait about 60 seconds before you retry.");
        }
        var code = (int)status;
        if (code >= 500)
        {
            return ToolErrors.Upstream($"Marvin failed with HTTP {code}.");
        }
        return new ToolException("invalid_request", $"Marvin answered HTTP {code}: {MarvinMessage(body)}");
    }

    private string MarvinMessage(string body)
    {
        var text = body.Trim();
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "error", "message", "reason" })
                {
                    if (doc.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                    {
                        text = value.GetString() ?? text;
                        break;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // The message is plain text.
        }

        if (tokens.ApiToken.Length > 0)
        {
            text = text.Replace(tokens.ApiToken, "***", StringComparison.Ordinal);
        }
        if (tokens.FullAccessToken is { Length: > 0 } full)
        {
            text = text.Replace(full, "***", StringComparison.Ordinal);
        }
        if (text.Length == 0)
        {
            return "no message";
        }
        return text.Length > 300 ? text[..300] + "..." : text;
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
}
