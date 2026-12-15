using MarvinMcp;
using MarvinMcp.Auth;
using MarvinMcp.Cli;
using MarvinMcp.Tools;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

if (args is ["connections", .. var cliArgs])
{
    return CliRunner.Run(cliArgs);
}

AppConfig config;
try
{
    config = AppConfig.FromEnvironment();
}
catch (ConfigException ex)
{
    Console.Error.WriteLine($"Configuration error: {ex.Message}");
    return 1;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(config);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient("marvin");
builder.Services.AddHttpClient("oauth").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);

builder.Services.AddSingleton(_ => new TokenCipher(config.EncryptionKey));
builder.Services.AddSingleton(_ =>
{
    var store = new AuthStore(config.DbPath);
    store.Initialize();
    return store;
});
builder.Services.AddSingleton<ICredentialVerifier, CredentialVerifier>();
builder.Services.AddSingleton<ClientRegistry>();
builder.Services.AddSingleton<LoginRequestStore>();
builder.Services.AddSingleton<LoginAttemptLimiter>();
builder.Services.AddSingleton<OAuthService>();
builder.Services.AddSingleton<ConnectionRegistry>();
builder.Services.AddSingleton<ToolRuntime>();

builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "marvin-mcp", Version = config.Version };
        options.ServerInstructions =
            "Amazing Marvin task manager. Use the read tools to see tasks, complete_task to finish a task, and braindump to capture many tasks at once. Dates are YYYY-MM-DD in the configured local timezone.";
    })
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithToolsFromAssembly();

var app = builder.Build();

app.UseMiddleware<AuthMiddleware>();
app.MapGet("/healthz", (AppConfig cfg) => Results.Json(new Dictionary<string, object?>
{
    ["status"] = "ok",
    ["version"] = cfg.Version,
}));
app.MapOAuthEndpoints();
app.MapMcp("/mcp");

app.Run();
return 0;

public partial class Program
{
}
