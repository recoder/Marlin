using System.Collections.Concurrent;
using MarvinMcp.Auth;
using MarvinMcp.Marvin;

namespace MarvinMcp.Tools;

public sealed record ConnectionContext(string GrantId, ConnectionTokens Tokens);

public sealed record MarvinRuntime(MarvinScheduler Scheduler, SingleFlightCache Cache);

/// <summary>One rate limiter and one cache per connection (per Marvin account).</summary>
public sealed class ConnectionRegistry(AppConfig config, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, MarvinRuntime> _runtimes = new();

    public MarvinRuntime Get(string grantId) =>
        _runtimes.GetOrAdd(grantId, _ => new MarvinRuntime(new MarvinScheduler(config, time), new SingleFlightCache(time)));
}

public sealed class ToolRuntime(
    IHttpContextAccessor http,
    ConnectionRegistry registry,
    AppConfig config,
    TimeProvider time,
    IHttpClientFactory httpFactory)
{
    public ToolSession ForCurrentRequest()
    {
        var connection = http.HttpContext?.Items[AuthMiddleware.ConnectionKey] as ConnectionContext
            ?? throw new InvalidOperationException("No Marvin connection for this request.");
        var runtime = registry.Get(connection.GrantId);
        var client = httpFactory.CreateClient("marvin");
        client.Timeout = config.MarvinHttpTimeout;
        var api = new MarvinApi(client, config, connection.Tokens, runtime.Scheduler, runtime.Cache);
        return new ToolSession(api, config, time, connection.Tokens, runtime);
    }
}
