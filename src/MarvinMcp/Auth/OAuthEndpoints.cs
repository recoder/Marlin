using System.Globalization;
using System.Text.Json;
using MarvinMcp.Marvin;

namespace MarvinMcp.Auth;

public static class OAuthEndpoints
{
    public const string LoginCookie = "marvin_oauth_login";

    public static void MapOAuthEndpoints(this WebApplication app)
    {
        app.MapGet("/.well-known/oauth-protected-resource/mcp", (AppConfig config) => Results.Json(OAuthDocuments.ProtectedResource(config)));
        app.MapGet("/.well-known/oauth-protected-resource", (AppConfig config) => Results.Json(OAuthDocuments.ProtectedResource(config)));
        app.MapGet("/.well-known/oauth-authorization-server", (AppConfig config) => Results.Json(OAuthDocuments.AuthorizationServer(config)));
        app.MapPost("/oauth/register", RegisterAsync);
        app.MapGet("/oauth/authorize", AuthorizeGetAsync);
        app.MapPost("/oauth/authorize", AuthorizePostAsync);
        app.MapPost("/oauth/token", TokenAsync);
        app.MapPost("/oauth/revoke", RevokeAsync);
    }

    private static async Task<IResult> RegisterAsync(HttpContext context, AuthStore store, TimeProvider time)
    {
        SetNoStore(context);
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.Json(
                new Dictionary<string, object?> { ["error"] = "invalid_client_metadata", ["error_description"] = "The body must be valid JSON." },
                statusCode: 400);
        }
        using (document)
        {
            try
            {
                var client = ClientRegistration.Validate(document.RootElement, time.GetUtcNow().ToUnixTimeMilliseconds(), OpaqueTokens.New);
                store.UpsertClient(client);
                return Results.Json(
                    new Dictionary<string, object?>
                    {
                        ["client_id"] = client.ClientId,
                        ["client_name"] = client.ClientName,
                        ["redirect_uris"] = client.RedirectUris,
                        ["token_endpoint_auth_method"] = "none",
                        ["grant_types"] = new[] { "authorization_code", "refresh_token" },
                        ["response_types"] = new[] { "code" },
                        ["client_id_issued_at"] = time.GetUtcNow().ToUnixTimeSeconds(),
                    },
                    statusCode: 201);
            }
            catch (OAuthException ex)
            {
                return Results.Json(
                    new Dictionary<string, object?> { ["error"] = ex.Error, ["error_description"] = ex.Description },
                    statusCode: ex.StatusCode);
            }
        }
    }

    private static async Task<IResult> AuthorizeGetAsync(HttpContext context, OAuthService oauth)
    {
        var query = context.Request.Query;
        var result = await oauth.ValidateAuthorizeAsync(
            new AuthorizeQuery(
                query["response_type"],
                query["client_id"],
                query["redirect_uri"],
                query["state"],
                query["code_challenge"],
                query["code_challenge_method"],
                query["resource"],
                query["scope"]),
            context.RequestAborted);

        if (result.RedirectUrl is not null)
        {
            return Results.Redirect(result.RedirectUrl);
        }
        if (result.Request is null)
        {
            return ErrorPage(context, 400, "Cannot start login", result.Error ?? "The login request is not valid.", allowStyle: true);
        }

        var requestId = oauth.CreateLogin(result.Request);
        context.Response.Cookies.Append(LoginCookie, requestId, new CookieOptions
        {
            HttpOnly = true,
            Secure = oauth.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase),
            SameSite = SameSiteMode.Strict,
            Path = "/oauth/authorize",
            MaxAge = TimeSpan.FromMinutes(10),
            IsEssential = true,
        });
        return LoginPage(context, result.Request, requestId, null, 200);
    }

    private static async Task<IResult> AuthorizePostAsync(HttpContext context, OAuthService oauth, LoginAttemptLimiter limiter)
    {
        if (!context.Request.HasFormContentType)
        {
            return ErrorPage(context, 400, "Cannot connect", "The login form was not sent correctly.", allowStyle: false);
        }
        if (!OriginAllowed(context.Request, oauth.PublicUrl))
        {
            return ErrorPage(context, 403, "Cannot connect", "The login form was sent from another site.", allowStyle: false);
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var requestId = form["request_id"].ToString();
        var cookie = context.Request.Cookies[LoginCookie];
        if (string.IsNullOrEmpty(requestId) || !string.Equals(requestId, cookie, StringComparison.Ordinal) || !oauth.TryGetLogin(requestId, out var request))
        {
            return ErrorPage(context, 400, "Login expired", "Start again from your MCP client.", allowStyle: false);
        }

        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!limiter.TryAcquire(ip, out var retryAfter))
        {
            context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return ErrorPage(context, 429, "Too many login attempts", "Wait a minute, then try again.", allowStyle: false);
        }

        var outcome = await oauth.CompleteLoginAsync(
            requestId,
            form["api_token"].ToString(),
            form["full_access_token"].ToString(),
            form["label"].ToString(),
            context.RequestAborted);
        if (outcome.RedirectUrl is not null)
        {
            return Results.Redirect(outcome.RedirectUrl);
        }
        return LoginPage(context, request, requestId, outcome.Error, 400);
    }

    private static async Task<IResult> TokenAsync(HttpContext context, OAuthService oauth)
    {
        if (!context.Request.HasFormContentType)
        {
            return OAuthError(context, 400, "invalid_request", "Send application/x-www-form-urlencoded form data.");
        }
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        try
        {
            TokenResponse tokens = form["grant_type"].ToString() switch
            {
                "authorization_code" => await oauth.ExchangeCodeAsync(
                    form["code"],
                    form["redirect_uri"],
                    form["client_id"],
                    form["code_verifier"],
                    form["resource"],
                    context.RequestAborted),
                "refresh_token" => await oauth.RefreshAsync(
                    form["refresh_token"],
                    form["client_id"],
                    form["resource"],
                    context.RequestAborted),
                _ => throw new OAuthException("unsupported_grant_type", "grant_type must be authorization_code or refresh_token."),
            };
            SetNoStore(context);
            return Results.Json(new Dictionary<string, object?>
            {
                ["access_token"] = tokens.AccessToken,
                ["token_type"] = "Bearer",
                ["expires_in"] = tokens.ExpiresIn,
                ["refresh_token"] = tokens.RefreshToken,
                ["scope"] = tokens.Scope,
            });
        }
        catch (OAuthException ex)
        {
            return OAuthError(context, ex.StatusCode, ex.Error, ex.Description);
        }
    }

    private static async Task<IResult> RevokeAsync(HttpContext context, OAuthService oauth)
    {
        if (!context.Request.HasFormContentType)
        {
            return OAuthError(context, 400, "invalid_request", "Send application/x-www-form-urlencoded form data.");
        }
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        try
        {
            oauth.Revoke(form["token"].ToString());
            SetNoStore(context);
            return Results.StatusCode(200);
        }
        catch (OAuthException ex)
        {
            return OAuthError(context, ex.StatusCode, ex.Error, ex.Description);
        }
    }

    private static IResult LoginPage(HttpContext context, AuthorizeRequest request, string requestId, string? error, int statusCode)
    {
        var nonce = OpaqueTokens.New();
        SetPageHeaders(context, nonce, formAction: FormAction(request.RedirectUri));
        return Results.Content(Pages.Login(request, requestId, error, nonce), "text/html; charset=utf-8", statusCode: statusCode);
    }

    private static IResult ErrorPage(HttpContext context, int statusCode, string title, string message, bool allowStyle)
    {
        var nonce = OpaqueTokens.New();
        SetPageHeaders(context, nonce, allowStyle);
        return Results.Content(Pages.Error(title, message, nonce), "text/html; charset=utf-8", statusCode: statusCode);
    }

    private static IResult OAuthError(HttpContext context, int statusCode, string error, string description)
    {
        SetNoStore(context);
        return Results.Json(
            new Dictionary<string, object?> { ["error"] = error, ["error_description"] = description },
            statusCode: statusCode);
    }

    private static void SetPageHeaders(HttpContext context, string nonce, bool allowStyle = true, string formAction = "'self'")
    {
        context.Response.Headers["Content-Security-Policy"] = allowStyle
            ? $"default-src 'none'; style-src 'nonce-{nonce}'; form-action {formAction}; frame-ancestors 'none'; base-uri 'none'"
            : "default-src 'none'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.CacheControl = "no-store";
    }

    private static void SetNoStore(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }

    // The login page sets Referrer-Policy: no-referrer. With that policy, browsers send
    // Origin: null (or no Origin) and no Referer when the login form is posted. The form
    // is still protected by the Sec-Fetch-Site header when present, and by the
    // SameSite=Strict login cookie together with the random request_id.
    public static bool OriginAllowed(HttpRequest request, string publicUrl)
    {
        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
        {
            return SameAuthority(origin, publicUrl);
        }
        var referer = request.Headers.Referer.ToString();
        if (referer.Length > 0)
        {
            return SameAuthority(referer, publicUrl);
        }
        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        return fetchSite.Length == 0 || string.Equals(fetchSite, "same-origin", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameAuthority(string source, string publicUrl) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), publicUrl, StringComparison.OrdinalIgnoreCase);

    // Chrome and Safari apply form-action to every redirect after a form post, not
    // only the first one. A client callback can redirect to another host: Muse's
    // callback on agent.meta.ai redirects to muse.ai. Allow all https redirects,
    // loopback http, and the scheme of a non-web redirect URI.
    public static string FormAction(string redirectUri)
    {
        const string allowed = "'self' https: http://localhost:* http://127.0.0.1:* http://[::1]:*";
        if (Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && uri.Scheme is not ("http" or "https"))
        {
            return $"{allowed} {uri.Scheme}:";
        }
        return allowed;
    }
}
