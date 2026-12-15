using System.Net;

namespace MarvinMcp.Auth;

public static class Pages
{
    public static string Login(AuthorizeRequest request, string requestId, string? error, string nonce)
    {
        var clientName = WebUtility.HtmlEncode(request.ClientName);
        var redirectHost = WebUtility.HtmlEncode(RedirectHost(request.RedirectUri));
        var errorHtml = error is null ? "" : $"<p class=\"error\" role=\"alert\">{WebUtility.HtmlEncode(error)}</p>";
        var id = WebUtility.HtmlEncode(requestId);
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Connect to Amazing Marvin</title>
            <style nonce="{{nonce}}">
            :root { color-scheme: light dark; }
            body { margin: 0; font-family: system-ui, sans-serif; line-height: 1.5; display: grid; place-items: center; min-height: 100vh; }
            main { width: min(100% - 2rem, 26rem); padding: 1.5rem; }
            h1 { font-size: 1.35rem; margin: 0 0 0.75rem; }
            .lead { margin: 0 0 1rem; }
            label { display: block; margin: 0 0 0.9rem; font-weight: 600; }
            input { display: block; width: 100%; box-sizing: border-box; margin-top: 0.3rem; padding: 0.55rem 0.65rem; font: inherit; border: 1px solid #8a8a8a; border-radius: 0.35rem; background: transparent; color: inherit; }
            button { font: inherit; font-weight: 600; padding: 0.6rem 1.1rem; border: 0; border-radius: 0.35rem; background: #2563eb; color: #fff; cursor: pointer; }
            .error { padding: 0.65rem 0.75rem; border-radius: 0.35rem; background: #fee2e2; color: #991b1b; }
            .hint, .small { font-size: 0.85rem; opacity: 0.8; }
            code { font-family: ui-monospace, monospace; }
            </style>
            </head>
            <body>
            <main>
            <h1>Connect to Amazing Marvin</h1>
            <p class="lead"><strong>{{clientName}}</strong> asks for access to your Marvin account. After you connect, the browser returns to <code>{{redirectHost}}</code>.</p>
            {{errorHtml}}
            <form method="post" action="/oauth/authorize" autocomplete="off">
            <input type="hidden" name="request_id" value="{{id}}">
            <label>Marvin API token (required)
            <input type="password" name="api_token" required autocomplete="off" spellcheck="false">
            </label>
            <label>Full access token (optional)
            <input type="password" name="full_access_token" autocomplete="off" spellcheck="false">
            </label>
            <label>Connection label (optional)
            <input type="text" name="label" maxlength="200" autocomplete="off">
            </label>
            <p class="hint">The API token is enough for read tools and capturing tasks. <code>get_doc</code> also needs a full access token. Find both tokens in Marvin under Settings, then API.</p>
            <p><button type="submit">Connect</button></p>
            </form>
            <p class="small">Your tokens are stored encrypted on this server. You can revoke this connection at any time.</p>
            </main>
            </body>
            </html>
            """;
    }

    public static string Error(string title, string message, string nonce)
    {
        var safeTitle = WebUtility.HtmlEncode(title);
        var safeMessage = WebUtility.HtmlEncode(message);
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{safeTitle}}</title>
            <style nonce="{{nonce}}">
            body { margin: 0; font-family: system-ui, sans-serif; line-height: 1.5; display: grid; place-items: center; min-height: 100vh; }
            main { width: min(100% - 2rem, 26rem); padding: 1.5rem; }
            h1 { font-size: 1.35rem; margin: 0 0 0.75rem; }
            </style>
            </head>
            <body>
            <main>
            <h1>{{safeTitle}}</h1>
            <p role="alert">{{safeMessage}}</p>
            </main>
            </body>
            </html>
            """;
    }

    private static string RedirectHost(string redirectUri)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
        {
            return redirectUri;
        }
        return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
    }
}
