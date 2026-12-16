using MarvinMcp.Auth;

namespace MarvinMcp.Tests;

public sealed class LoginPagePolicyTests
{
    private const string Allowed = "'self' https: http://localhost:* http://127.0.0.1:* http://[::1]:*";

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback")]
    [InlineData("https://agent.meta.ai/api/hatch/oauth/callback")]
    [InlineData("https://muse.ai/api/hatch/oauth/callback")]
    [InlineData("https://client.test:8443/cb")]
    [InlineData("http://localhost:7777/cb")]
    [InlineData("http://127.0.0.1:1234/cb")]
    [InlineData("http://[::1]:1234/cb")]
    [InlineData("not a url")]
    public void FormAction_AllowsHttpsAndLoopbackRedirects(string redirectUri) =>
        Assert.Equal(Allowed, OAuthEndpoints.FormAction(redirectUri));

    [Fact]
    public void FormAction_AddsCustomScheme() =>
        Assert.Equal(Allowed + " cursor:", OAuthEndpoints.FormAction("cursor://callback"));
}
