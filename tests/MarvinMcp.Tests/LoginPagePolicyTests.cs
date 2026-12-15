using MarvinMcp.Auth;

namespace MarvinMcp.Tests;

public sealed class LoginPagePolicyTests
{
    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "'self' https://claude.ai")]
    [InlineData("https://client.test/callback", "'self' https://client.test")]
    [InlineData("http://localhost:7777/cb", "'self' http://localhost:7777")]
    [InlineData("http://127.0.0.1:1234/cb", "'self' http://127.0.0.1:1234")]
    [InlineData("https://client.test:8443/cb", "'self' https://client.test:8443")]
    [InlineData("cursor://callback", "'self' cursor:")]
    [InlineData("not a url", "'self'")]
    public void FormAction_AllowsSelfAndClientRedirectOrigin(string redirectUri, string expected) =>
        Assert.Equal(expected, OAuthEndpoints.FormAction(redirectUri));
}
