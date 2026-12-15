using MarvinMcp.Tools;

namespace MarvinMcp.Auth;

/// <summary>Checks the Origin header and the OAuth bearer token for MCP requests.</summary>
public sealed class AuthMiddleware(RequestDelegate next, OAuthService oauth, AppConfig config)
{
    public const string ConnectionKey = "MarvinMcp.Connection";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/mcp"))
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (!string.IsNullOrEmpty(origin) && !OriginMatches(origin))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"error\":\"forbidden_origin\"}");
                return;
            }

            var header = context.Request.Headers.Authorization.ToString();
            var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
            var connection = string.IsNullOrEmpty(token) ? null : oauth.Authenticate(token);
            if (connection is null)
            {
                var challenge = $"Bearer resource_metadata=\"{config.PublicUrl}/.well-known/oauth-protected-resource/mcp\", scope=\"marvin\"";
                if (!string.IsNullOrEmpty(header))
                {
                    challenge += ", error=\"invalid_token\"";
                }
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = challenge;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"error\":\"invalid_token\"}");
                return;
            }
            context.Items[ConnectionKey] = connection;
        }
        await next(context);
    }

    private bool OriginMatches(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }
        return string.Equals(uri.GetLeftPart(UriPartial.Authority), config.PublicUrl, StringComparison.OrdinalIgnoreCase);
    }
}
