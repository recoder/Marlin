using System.Text.Json;

namespace MarvinMcp.Auth;

public interface ICredentialVerifier
{
    Task<(bool ApiValid, bool FullValid)> VerifyAsync(string apiToken, string? fullAccessToken, CancellationToken ct = default);
}

/// <summary>Checks Marvin tokens during login. Requests are spaced like normal Marvin calls.</summary>
public sealed class CredentialVerifier(IHttpClientFactory httpFactory, AppConfig config, TimeProvider time) : ICredentialVerifier
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;

    public async Task<(bool ApiValid, bool FullValid)> VerifyAsync(string apiToken, string? fullAccessToken, CancellationToken ct = default)
    {
        var http = httpFactory.CreateClient("marvin");
        http.Timeout = config.MarvinHttpTimeout;

        var apiValid = await CheckAsync(
            http,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"{config.MarvinBaseUrl}/test");
                request.Headers.TryAddWithoutValidation("X-API-Token", apiToken);
                request.Headers.TryAddWithoutValidation("X-Auto-Complete", "false");
                return request;
            },
            body => body.Trim().Equals("OK", StringComparison.OrdinalIgnoreCase),
            ct).ConfigureAwait(false);

        if (!apiValid)
        {
            return (false, fullAccessToken is null);
        }
        if (string.IsNullOrEmpty(fullAccessToken))
        {
            return (true, true);
        }

        var fullValid = await CheckAsync(
            http,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"{config.MarvinBaseUrl}/doc?id=profile");
                request.Headers.TryAddWithoutValidation("X-Full-Access-Token", fullAccessToken);
                request.Headers.TryAddWithoutValidation("X-Auto-Complete", "false");
                return request;
            },
            body =>
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    return document.RootElement.ValueKind == JsonValueKind.Object
                        && !document.RootElement.TryGetProperty("error", out _);
                }
                catch (JsonException)
                {
                    return false;
                }
            },
            ct).ConfigureAwait(false);

        return (true, fullValid);
    }

    private async Task<bool> CheckAsync(
        HttpClient http,
        Func<HttpRequestMessage> createRequest,
        Func<string, bool> validate,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var delay = _lastRequestAt + config.MarvinMinRequestInterval - time.GetUtcNow();
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, time, ct).ConfigureAwait(false);
            }
            _lastRequestAt = time.GetUtcNow();

            using var request = createRequest();
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return validate(body);
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }
}
