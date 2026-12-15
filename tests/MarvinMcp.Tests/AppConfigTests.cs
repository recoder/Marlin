using MarvinMcp;

namespace MarvinMcp.Tests;

public sealed class AppConfigTests
{
    private static readonly string ValidKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    private static Func<string, string?> Env(Dictionary<string, string> values) =>
        name => values.TryGetValue(name, out var value) ? value : null;

    [Fact]
    public void Load_ReadsValuesAndDefaults()
    {
        var config = AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com/",
            ["MCP_ENCRYPTION_KEY"] = ValidKey,
        }));

        Assert.Equal("https://marvin.example.com", config.PublicUrl);
        Assert.Equal("https://marvin.example.com/mcp", config.McpResourceUrl);
        Assert.Equal("/data", config.DataDir);
        Assert.Equal("/data/marvin.db", config.DbPath);
        Assert.Equal("https://serv.amazingmarvin.com/api", config.MarvinBaseUrl);
        Assert.Equal(0, config.MarvinTimezoneOffsetMinutes);
        Assert.Equal(TimeSpan.FromSeconds(3), config.MarvinMinRequestInterval);
        Assert.Equal(1440, config.MarvinDailyQueryLimit);
        Assert.Equal(TimeSpan.FromSeconds(20), config.MarvinHttpTimeout);
        Assert.Equal(TimeSpan.FromSeconds(300), config.MarvinCacheTtl);
        Assert.Equal(TimeSpan.FromMinutes(60), config.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(30), config.RefreshTokenLifetime);
    }

    [Fact]
    public void Load_ReadsOptionalValues()
    {
        var config = AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com",
            ["MCP_ENCRYPTION_KEY"] = ValidKey,
            ["MCP_DATA_DIR"] = "/tmp/marvin",
            ["MCP_ACCESS_TOKEN_TTL_MINUTES"] = "15",
            ["MCP_REFRESH_TOKEN_TTL_DAYS"] = "7",
            ["MARVIN_BASE_URL"] = "https://marvin.local/api/",
            ["MARVIN_TIMEZONE_OFFSET_MINUTES"] = "-300",
            ["MARVIN_MIN_REQUEST_INTERVAL_SECONDS"] = "0",
            ["MARVIN_DAILY_QUERY_LIMIT"] = "100",
            ["MARVIN_HTTP_TIMEOUT_SECONDS"] = "5",
            ["MARVIN_CACHE_TTL_SECONDS"] = "60",
        }));

        Assert.Equal("/tmp/marvin/marvin.db", config.DbPath);
        Assert.Equal(TimeSpan.FromMinutes(15), config.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(7), config.RefreshTokenLifetime);
        Assert.Equal("https://marvin.local/api", config.MarvinBaseUrl);
        Assert.Equal(-300, config.MarvinTimezoneOffsetMinutes);
        Assert.Equal(TimeSpan.Zero, config.MarvinMinRequestInterval);
        Assert.Equal(100, config.MarvinDailyQueryLimit);
        Assert.Equal(TimeSpan.FromSeconds(5), config.MarvinHttpTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), config.MarvinCacheTtl);
    }

    [Fact]
    public void Load_RequiresPublicUrl()
    {
        var error = Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new() { ["MCP_ENCRYPTION_KEY"] = ValidKey })));
        Assert.Contains("MCP_PUBLIC_URL", error.Message);
    }

    [Theory]
    [InlineData("http://marvin.example.com")]
    [InlineData("marvin.example.com")]
    [InlineData("ftp://marvin.example.com")]
    [InlineData("https://marvin.example.com/path")]
    public void Load_RejectsBadPublicUrl(string url)
    {
        var error = Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = url,
            ["MCP_ENCRYPTION_KEY"] = ValidKey,
        })));
        Assert.Contains("MCP_PUBLIC_URL", error.Message);
    }

    [Theory]
    [InlineData("http://localhost:8080")]
    [InlineData("http://127.0.0.1:8080")]
    public void Load_AllowsHttpOnLoopbackForTests(string url)
    {
        var config = AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = url,
            ["MCP_ENCRYPTION_KEY"] = ValidKey,
        }));
        Assert.Equal(url, config.PublicUrl);
    }

    [Fact]
    public void Load_RequiresKeyOf32Bytes()
    {
        Assert.Contains("MCP_ENCRYPTION_KEY", Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com",
        }))).Message);

        Assert.Contains("MCP_ENCRYPTION_KEY", Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com",
            ["MCP_ENCRYPTION_KEY"] = Convert.ToBase64String(new byte[16]),
        }))).Message);

        Assert.Contains("MCP_ENCRYPTION_KEY", Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com",
            ["MCP_ENCRYPTION_KEY"] = "not base64!",
        }))).Message);
    }

    [Fact]
    public void Load_RejectsBadNumbers()
    {
        var error = Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com",
            ["MCP_ENCRYPTION_KEY"] = ValidKey,
            ["MARVIN_DAILY_QUERY_LIMIT"] = "0",
        })));
        Assert.Contains("MARVIN_DAILY_QUERY_LIMIT", error.Message);

        var error2 = Assert.Throws<ConfigException>(() => AppConfig.Load(Env(new()
        {
            ["MCP_PUBLIC_URL"] = "https://marvin.example.com",
            ["MCP_ENCRYPTION_KEY"] = ValidKey,
            ["MARVIN_TIMEZONE_OFFSET_MINUTES"] = "900",
        })));
        Assert.Contains("MARVIN_TIMEZONE_OFFSET_MINUTES", error2.Message);
    }
}
