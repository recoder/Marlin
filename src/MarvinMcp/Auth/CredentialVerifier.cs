using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MarvinMcp.Auth;

public sealed record CredentialCheck(string? ApiError, string? FullError)
{
    public bool ApiValid => ApiError is null;
    public bool FullValid => FullError is null;
}

public interface ICredentialVerifier
{
    Task<CredentialCheck> VerifyAsync(string apiToken, string? fullAccessToken, CancellationToken ct = default);
}

/// <summary>Checks Marvin tokens during login. Requests are spaced like normal Marvin calls.</summary>
public sealed class CredentialVerifier(
    IHttpClientFactory httpFactory,
    AppConfig config,
    TimeProvider time,
    ILogger<CredentialVerifier> logger) : ICredentialVerifier
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;

    public async Task<CredentialCheck> VerifyAsync(string apiToken, string? fullAccessToken, CancellationToken ct = default)
    {
        var http = httpFactory.CreateClient("marvin");
        http.Timeout = config.MarvinHttpTimeout;

        var apiError = await CheckAsync(
            http,
            "API token",
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"{config.MarvinBaseUrl}/test");
                request.Headers.TryAddWithoutValidation("X-API-Token", apiToken);
                request.Headers.TryAddWithoutValidation("X-Auto-Complete", "false");
                return request;
            },
            body => body.Trim().Equals("OK", StringComparison.OrdinalIgnoreCase)
                ? null
                : "Marvin did not accept the API token. Check the token and try again.",
            ct).ConfigureAwait(false);

        if (apiError is not null)
        {
            return new CredentialCheck(apiError, null);
        }
        if (string.IsNullOrEmpty(fullAccessToken))
        {
            return new CredentialCheck(null, null);
        }

        var fullError = await CheckAsync(
            http,
            "full access token",
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, $"{config.MarvinBaseUrl}/doc?id=profile");
                request.Headers.TryAddWithoutValidation("X-Full-Access-Token", fullAccessToken);
                request.Headers.TryAddWithoutValidation("X-Auto-Complete", "false");
                return request;
            },
            body => FullTokenAccepted(body)
                ? null
                : "Marvin did not accept the full access token. Check the token and try again.",
            ct).ConfigureAwait(false);

        return new CredentialCheck(null, fullError);
    }

    // A valid full token is accepted even when the document does not exist:
    // Marvin answers 200 with {"error":"not_found"} for a missing document.
    private static bool FullTokenAccepted(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (!root.TryGetProperty("error", out var error))
            {
                return true;
            }
            return error.ValueKind == JsonValueKind.String
                && string.Equals(error.GetString(), "not_found", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<string?> CheckAsync(
        HttpClient http,
        string tokenKind,
        Func<HttpRequestMessage> createRequest,
        Func<string, string?> validate,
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
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                logger.LogWarning("Marvin rejected the {TokenKind} during login (HTTP {StatusCode}).", tokenKind, (int)response.StatusCode);
                return $"Marvin rejected the {tokenKind}. Check the token and try again.";
            }
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Marvin {TokenKind} check returned HTTP {StatusCode} for {Path}.",
                    tokenKind,
                    (int)response.StatusCode,
                    request.RequestUri!.AbsolutePath);
                return $"Marvin returned HTTP {(int)response.StatusCode} while checking the {tokenKind}. Try again later.";
            }
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var error = validate(body);
            if (error is not null)
            {
                logger.LogWarning("Marvin did not accept the {TokenKind} during login.", tokenKind);
            }
            return error;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Could not reach Marvin to check the {TokenKind}: {Message}", tokenKind, ex.Message);
            return $"Could not reach Marvin to check the {tokenKind}. Try again later.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Marvin {TokenKind} check timed out after {TimeoutSeconds} seconds.", tokenKind, (int)config.MarvinHttpTimeout.TotalSeconds);
            return $"Marvin did not answer in time while checking the {tokenKind}. Try again later.";
        }
        finally
        {
            _gate.Release();
        }
    }
}
