namespace MarvinMcp;

public sealed class ConfigException(string message) : Exception(message);

public sealed record AppConfig
{
    public required string PublicUrl { get; init; }
    public required byte[] EncryptionKey { get; init; }
    public string DataDir { get; init; } = "/data";
    public TimeSpan AccessTokenLifetime { get; init; } = TimeSpan.FromMinutes(60);
    public TimeSpan RefreshTokenLifetime { get; init; } = TimeSpan.FromDays(30);
    public string MarvinBaseUrl { get; init; } = "https://serv.amazingmarvin.com/api";
    public int MarvinTimezoneOffsetMinutes { get; init; }
    public TimeSpan MarvinMinRequestInterval { get; init; } = TimeSpan.FromSeconds(3);
    public int MarvinDailyQueryLimit { get; init; } = 1440;
    public TimeSpan MarvinHttpTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan MarvinCacheTtl { get; init; } = TimeSpan.FromSeconds(300);

    public string McpResourceUrl => $"{PublicUrl}/mcp";
    public TimeSpan LocalOffset => TimeSpan.FromMinutes(MarvinTimezoneOffsetMinutes);
    public string DbPath => Path.Combine(DataDir, "marvin.db");
    public string Version => typeof(AppConfig).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static AppConfig FromEnvironment() => Load(Environment.GetEnvironmentVariable);

    public static AppConfig Load(Func<string, string?> get) => new()
    {
        PublicUrl = RequirePublicUrl(get("MCP_PUBLIC_URL")),
        EncryptionKey = RequireKey(get("MCP_ENCRYPTION_KEY")),
        DataDir = NonEmpty(get("MCP_DATA_DIR")) ?? "/data",
        AccessTokenLifetime = TimeSpan.FromMinutes(GetInt(get, "MCP_ACCESS_TOKEN_TTL_MINUTES", 60, 1, 100_000)),
        RefreshTokenLifetime = TimeSpan.FromDays(GetInt(get, "MCP_REFRESH_TOKEN_TTL_DAYS", 30, 1, 3_650)),
        MarvinBaseUrl = OptionalUrl(get("MARVIN_BASE_URL"), "https://serv.amazingmarvin.com/api", "MARVIN_BASE_URL"),
        MarvinTimezoneOffsetMinutes = GetInt(get, "MARVIN_TIMEZONE_OFFSET_MINUTES", 0, -840, 840),
        MarvinMinRequestInterval = TimeSpan.FromSeconds(GetInt(get, "MARVIN_MIN_REQUEST_INTERVAL_SECONDS", 3, 0, 3_600)),
        MarvinDailyQueryLimit = GetInt(get, "MARVIN_DAILY_QUERY_LIMIT", 1_440, 1, 100_000),
        MarvinHttpTimeout = TimeSpan.FromSeconds(GetInt(get, "MARVIN_HTTP_TIMEOUT_SECONDS", 20, 1, 600)),
        MarvinCacheTtl = TimeSpan.FromSeconds(GetInt(get, "MARVIN_CACHE_TTL_SECONDS", 300, 0, 86_400)),
    };

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int GetInt(Func<string, string?> get, string name, int defaultValue, int min, int max)
    {
        var raw = NonEmpty(get(name));
        if (raw is null)
        {
            return defaultValue;
        }
        if (!int.TryParse(raw, out var value) || value < min || value > max)
        {
            throw new ConfigException($"{name} must be an integer between {min} and {max}.");
        }
        return value;
    }

    private static string RequirePublicUrl(string? value)
    {
        var raw = NonEmpty(value) ?? throw new ConfigException("MCP_PUBLIC_URL is required.");
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new ConfigException("MCP_PUBLIC_URL must be an absolute URL, for example https://marvin.example.com.");
        }
        var https = uri.Scheme == Uri.UriSchemeHttps;
        var localHttp = uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
        if (!https && !localHttp)
        {
            throw new ConfigException("MCP_PUBLIC_URL must use https:// (http:// is allowed only for localhost tests).");
        }
        if (uri.AbsolutePath is not ("" or "/"))
        {
            throw new ConfigException("MCP_PUBLIC_URL must not have a path.");
        }
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static string OptionalUrl(string? value, string defaultValue, string name)
    {
        var raw = NonEmpty(value) ?? defaultValue;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ConfigException($"{name} must be an absolute http:// or https:// URL.");
        }
        return raw.TrimEnd('/');
    }

    private static byte[] RequireKey(string? value)
    {
        var raw = NonEmpty(value) ?? throw new ConfigException("MCP_ENCRYPTION_KEY is required.");
        byte[] key;
        try
        {
            key = Convert.FromBase64String(raw);
        }
        catch (FormatException)
        {
            throw new ConfigException("MCP_ENCRYPTION_KEY must be 32 random bytes in base64 (openssl rand -base64 32).");
        }
        if (key.Length != 32)
        {
            throw new ConfigException("MCP_ENCRYPTION_KEY must be 32 random bytes in base64 (openssl rand -base64 32).");
        }
        return key;
    }
}
