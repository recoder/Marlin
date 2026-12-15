using MarvinMcp.Auth;
using Microsoft.AspNetCore.Http;

namespace MarvinMcp.Tests;

public sealed class OriginCheckTests
{
    private const string PublicUrl = "https://marvin.test";

    private static bool Allowed(string? origin = null, string? referer = null, string? fetchSite = null)
    {
        var context = new DefaultHttpContext();
        if (origin is not null)
        {
            context.Request.Headers.Origin = origin;
        }
        if (referer is not null)
        {
            context.Request.Headers.Referer = referer;
        }
        if (fetchSite is not null)
        {
            context.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        }
        return OAuthEndpoints.OriginAllowed(context.Request, PublicUrl);
    }

    [Theory]
    [InlineData("https://marvin.test", true)]
    [InlineData("https://MARVIN.test", true)]
    [InlineData("https://evil.test", false)]
    [InlineData("http://marvin.test", false)]
    [InlineData("https://marvin.test:8443", false)]
    public void OriginHeader_MustMatchPublicUrl(string origin, bool expected) =>
        Assert.Equal(expected, Allowed(origin: origin, fetchSite: "same-origin"));

    [Fact]
    public void NoReferrerFormPost_FromSameOrigin_IsAllowed()
    {
        // Under Referrer-Policy: no-referrer, browsers send Origin: null or no Origin,
        // and no Referer, on a form post from the login page itself.
        Assert.True(Allowed(origin: "null", fetchSite: "same-origin"));
        Assert.True(Allowed(fetchSite: "same-origin"));
    }

    [Fact]
    public void NoReferrerFormPost_FromCrossSite_IsRejected()
    {
        Assert.False(Allowed(origin: "null", fetchSite: "cross-site"));
        Assert.False(Allowed(origin: "null", fetchSite: "same-site"));
        Assert.False(Allowed(fetchSite: "cross-site"));
    }

    [Fact]
    public void UnusableOrigin_WithoutFetchMetadata_IsLeftToCookieAndRequestId()
    {
        Assert.True(Allowed(origin: "null"));
        Assert.True(Allowed());
    }

    [Fact]
    public void Referer_IsCheckedWhenOriginIsUnusable()
    {
        Assert.True(Allowed(origin: "null", referer: "https://marvin.test/oauth/authorize?x=1"));
        Assert.False(Allowed(origin: "null", referer: "https://evil.test/page"));
        Assert.False(Allowed(referer: "https://evil.test/page"));
        Assert.False(Allowed(origin: "https://evil.test", referer: "https://marvin.test/oauth/authorize"));
    }
}
