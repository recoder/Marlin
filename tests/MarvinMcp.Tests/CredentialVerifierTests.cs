using System.Net;
using MarvinMcp.Auth;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace MarvinMcp.Tests;

public sealed class CredentialVerifierTests
{
    private static (CredentialVerifier Verifier, StubHandler Handler) Create(Func<HttpRequestMessage, string?, HttpResponseMessage> handler)
    {
        var stub = new StubHandler(handler);
        var factory = new SingleHandlerHttpClientFactory(stub);
        var time = new FakeTimeProvider(TestConfig.Noon);
        return (new CredentialVerifier(factory, TestConfig.Create(), time, NullLogger<CredentialVerifier>.Instance), stub);
    }

    [Fact]
    public async Task ValidTokens_AcceptMissingProfileDocument()
    {
        var (verifier, handler) = Create((request, _) =>
            request.RequestUri!.AbsolutePath == "/api/test"
                ? Http.Text("OK")
                : Http.Json("""{"error":"not_found","reason":"missing"}"""));

        var check = await verifier.VerifyAsync("api-token", "full-token");

        Assert.Null(check.ApiError);
        Assert.Null(check.FullError);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/api/test", handler.Requests[0].Path);
        Assert.Equal("api-token", handler.Requests[0].Header("X-API-Token"));
        Assert.False(handler.Requests[0].HasHeader("X-Full-Access-Token"));
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal("/api/doc", handler.Requests[1].Path);
        Assert.Equal("?id=profile", handler.Requests[1].Query);
        Assert.Equal("full-token", handler.Requests[1].Header("X-Full-Access-Token"));
    }

    [Fact]
    public async Task ValidTokens_AcceptExistingDocument_AndSkipFullCheckWhenFullTokenIsAbsent()
    {
        var (verifier, handler) = Create((request, _) =>
            request.RequestUri!.AbsolutePath == "/api/test"
                ? Http.Text("ok\n")
                : Http.Json("""{"_id":"profile","val":1}"""));

        var withFull = await verifier.VerifyAsync("api-token", "full-token");
        Assert.Null(withFull.ApiError);
        Assert.Null(withFull.FullError);

        var withoutFull = await verifier.VerifyAsync("api-token", null);
        Assert.Null(withoutFull.ApiError);
        Assert.Null(withoutFull.FullError);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task RejectedApiToken_ReportsApiToken()
    {
        var (verifier, handler) = Create((_, _) => Http.Error(HttpStatusCode.Unauthorized));

        var check = await verifier.VerifyAsync("bad-token", "full-token");

        Assert.Equal("Marvin rejected the API token. Check the token and try again.", check.ApiError);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task RejectedFullToken_ReportsFullToken()
    {
        var (verifier, _) = Create((request, _) =>
            request.RequestUri!.AbsolutePath == "/api/test"
                ? Http.Text("OK")
                : Http.Error(HttpStatusCode.Forbidden));

        var check = await verifier.VerifyAsync("api-token", "bad-full");

        Assert.Null(check.ApiError);
        Assert.Equal("Marvin rejected the full access token. Check the token and try again.", check.FullError);
    }

    [Fact]
    public async Task NonOkTestBody_IsRejected()
    {
        var (verifier, _) = Create((_, _) => Http.Text("not ok"));

        var check = await verifier.VerifyAsync("api-token", null);

        Assert.Contains("did not accept the API token", check.ApiError);
    }

    [Theory]
    [InlineData("""{"error":"unauthorized"}""")]
    [InlineData("<html>login</html>")]
    [InlineData("[]")]
    public async Task UnexpectedDocBody_IsRejected(string body)
    {
        var (verifier, _) = Create((request, _) =>
            request.RequestUri!.AbsolutePath == "/api/test"
                ? Http.Text("OK")
                : Http.Text(body));

        var check = await verifier.VerifyAsync("api-token", "full-token");

        Assert.Null(check.ApiError);
        Assert.Contains("did not accept the full access token", check.FullError);
    }

    [Fact]
    public async Task ServerError_ReportsStatusCode()
    {
        var (verifier, _) = Create((_, _) => Http.Error(HttpStatusCode.InternalServerError));

        var check = await verifier.VerifyAsync("api-token", null);

        Assert.Contains("HTTP 500", check.ApiError);
        Assert.Contains("Try again later", check.ApiError);
    }

    [Fact]
    public async Task NetworkFailure_ReportsUnreachable()
    {
        var (verifier, _) = Create((_, _) => throw new HttpRequestException("connection refused"));

        var check = await verifier.VerifyAsync("api-token", null);

        Assert.Contains("Could not reach Marvin", check.ApiError);
    }

    [Fact]
    public async Task Timeout_ReportsNoAnswer()
    {
        var (verifier, _) = Create((_, _) => throw new TaskCanceledException("timeout"));

        var check = await verifier.VerifyAsync("api-token", null);

        Assert.Contains("did not answer in time", check.ApiError);
    }
}
