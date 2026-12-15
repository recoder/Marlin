using System.Net;
using System.Text;
using System.Text.Json;
using MarvinMcp;
using MarvinMcp.Auth;
using MarvinMcp.Marvin;
using MarvinMcp.Tools;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace MarvinMcp.Tests;

internal static class TestConfig
{
    public static AppConfig Create(
        string publicUrl = "https://marvin.test",
        int offset = 0,
        TimeSpan? minInterval = null,
        int dailyLimit = 1440,
        TimeSpan? cacheTtl = null,
        TimeSpan? accessTtl = null)
    {
        return new AppConfig
        {
            PublicUrl = publicUrl,
            EncryptionKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)],
            DataDir = Path.Combine(Path.GetTempPath(), "marvin-mcp-tests", Guid.NewGuid().ToString("N")),
            MarvinBaseUrl = "https://marvin.test/api",
            MarvinTimezoneOffsetMinutes = offset,
            MarvinMinRequestInterval = minInterval ?? TimeSpan.Zero,
            MarvinDailyQueryLimit = dailyLimit,
            MarvinCacheTtl = cacheTtl ?? TimeSpan.FromSeconds(300),
            AccessTokenLifetime = accessTtl ?? TimeSpan.FromMinutes(60),
        };
    }

    public static readonly DateTimeOffset Noon = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? Body)
{
    public string Path => Uri.AbsolutePath;
    public string Query => Uri.Query;
    public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : "";
    public JsonElement Json() => JsonDocument.Parse(Body!).RootElement.Clone();
    public bool HasHeader(string name) => Headers.ContainsKey(name);
}

internal sealed class StubHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> handler) : HttpMessageHandler
{
    public List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, headers, body));
        return handler(request, body);
    }
}

internal static class Http
{
    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    public static HttpResponseMessage Error(HttpStatusCode status, string body = "") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    public static HttpResponseMessage Empty(HttpStatusCode status = HttpStatusCode.NoContent) => new(status);
}

internal sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

internal sealed class SessionKit
{
    public required ToolSession Session { get; init; }
    public required StubHandler Handler { get; init; }
    public required FakeTimeProvider Time { get; init; }
    public required AppConfig Config { get; init; }

    public static SessionKit Create(
        Func<HttpRequestMessage, string?, HttpResponseMessage> handler,
        string? fullToken = null,
        int offset = 0,
        TimeSpan? cacheTtl = null,
        DateTimeOffset? now = null,
        int dailyLimit = 1440,
        TimeSpan? accessTtl = null)
    {
        var config = TestConfig.Create(offset: offset, cacheTtl: cacheTtl, dailyLimit: dailyLimit, accessTtl: accessTtl);
        var time = new FakeTimeProvider(now ?? TestConfig.Noon);
        var stub = new StubHandler(handler);
        var http = new HttpClient(stub);
        var scheduler = new MarvinScheduler(time, config.MarvinMinRequestInterval, config.MarvinDailyQueryLimit, config.MarvinHttpTimeout, config.LocalOffset);
        var cache = new SingleFlightCache(time);
        var tokens = new ConnectionTokens("api-token", fullToken);
        var api = new MarvinApi(http, config, tokens, scheduler, cache);
        var runtime = new MarvinRuntime(scheduler, cache);
        return new SessionKit
        {
            Session = new ToolSession(api, config, time, tokens, runtime),
            Handler = stub,
            Time = time,
            Config = config,
        };
    }
}

internal sealed class ToolKit
{
    public required ToolRuntime Runtime { get; init; }
    public required StubHandler Handler { get; init; }
    public required FakeTimeProvider Time { get; init; }
    public required AppConfig Config { get; init; }
    public required HttpContextAccessor Accessor { get; init; }

    public static ToolKit Create(
        Func<HttpRequestMessage, string?, HttpResponseMessage> handler,
        string? fullToken = null,
        int offset = 0)
    {
        var config = TestConfig.Create(offset: offset);
        var time = new FakeTimeProvider(TestConfig.Noon);
        var stub = new StubHandler(handler);
        var factory = new SingleHandlerHttpClientFactory(stub);
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext(),
        };
        accessor.HttpContext.Items[AuthMiddleware.ConnectionKey] = new ConnectionContext("grant-1", new ConnectionTokens("api-token", fullToken));
        var runtime = new ToolRuntime(accessor, new ConnectionRegistry(config, time), config, time, factory);
        return new ToolKit
        {
            Runtime = runtime,
            Handler = stub,
            Time = time,
            Config = config,
            Accessor = accessor,
        };
    }
}

internal sealed class FakeVerifier : ICredentialVerifier
{
    public bool ApiValid { get; set; } = true;
    public bool FullValid { get; set; } = true;
    public List<(string Api, string? Full)> Calls { get; } = [];

    public Task<CredentialCheck> VerifyAsync(string apiToken, string? fullAccessToken, CancellationToken ct = default)
    {
        Calls.Add((apiToken, fullAccessToken));
        return Task.FromResult(new CredentialCheck(
            ApiValid ? null : "Marvin rejected the API token. Check the token and try again.",
            FullValid ? null : "Marvin rejected the full access token. Check the token and try again."));
    }
}

internal sealed class OAuthHarness : IDisposable
{
    private OAuthHarness(
        AppConfig config,
        AuthStore store,
        FakeTimeProvider time,
        OAuthService service,
        FakeVerifier verifier,
        LoginRequestStore logins,
        TokenCipher cipher,
        string dbPath,
        StubHandler handler)
    {
        Config = config;
        Store = store;
        Time = time;
        Service = service;
        Verifier = verifier;
        Logins = logins;
        Cipher = cipher;
        DbPath = dbPath;
        Handler = handler;
    }

    public AppConfig Config { get; }
    public AuthStore Store { get; }
    public FakeTimeProvider Time { get; }
    public OAuthService Service { get; }
    public FakeVerifier Verifier { get; }
    public LoginRequestStore Logins { get; }
    public TokenCipher Cipher { get; }
    public string DbPath { get; }
    public StubHandler Handler { get; }

    public static OAuthHarness Create(Func<HttpRequestMessage, string?, HttpResponseMessage>? clientHandler = null)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), "marvin-mcp-tests", Guid.NewGuid().ToString("N") + ".db");
        var config = TestConfig.Create();
        var time = new FakeTimeProvider(TestConfig.Noon);
        var store = new AuthStore(dbPath);
        store.Initialize();
        var cipher = new TokenCipher(config.EncryptionKey);
        var handler = new StubHandler(clientHandler ?? ((_, _) => Http.Error(HttpStatusCode.NotFound)));
        var registry = new ClientRegistry(new SingleHandlerHttpClientFactory(handler), store, time, NullLogger<ClientRegistry>.Instance);
        var logins = new LoginRequestStore(time);
        var verifier = new FakeVerifier();
        var service = new OAuthService(config, store, cipher, registry, verifier, logins, time);
        return new OAuthHarness(config, store, time, service, verifier, logins, cipher, dbPath, handler);
    }

    public void RegisterClient(string clientId = "client-1", string name = "Test Client", string redirectUri = "https://client.test/callback")
    {
        Store.UpsertClient(new ClientRecord(clientId, name, [redirectUri], "dynamic", 0));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                File.Delete(DbPath + suffix);
            }
            catch (IOException)
            {
            }
        }
    }
}
