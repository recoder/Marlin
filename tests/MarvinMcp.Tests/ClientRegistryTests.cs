using System.Net;
using System.Text.Json;
using MarvinMcp.Auth;

namespace MarvinMcp.Tests;

public sealed class ClientRegistryTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Dcr_AcceptsValidPublicClient()
    {
        var client = ClientRegistration.Validate(
            Json("""{"client_name":"My App","redirect_uris":["https://app.test/cb","http://127.0.0.1:9999/cb","https://app.test/cb"],"token_endpoint_auth_method":"none"}"""),
            123, () => "generated");
        Assert.Equal("generated", client.ClientId);
        Assert.Equal("My App", client.ClientName);
        Assert.Equal(["https://app.test/cb", "http://127.0.0.1:9999/cb"], client.RedirectUris);
        Assert.Equal("dynamic", client.Source);
    }

    [Theory]
    [InlineData("""{"redirect_uris":["https://app.test/cb"]}""")]
    [InlineData("""{"client_name":"","redirect_uris":["https://app.test/cb"]}""")]
    [InlineData("""{"client_name":"App","redirect_uris":[]}""")]
    [InlineData("""{"client_name":"App","redirect_uris":["http://app.test/cb"]}""")]
    [InlineData("""{"client_name":"App","redirect_uris":["https://app.test/cb#frag"]}""")]
    [InlineData("""{"client_name":"App","redirect_uris":"https://app.test/cb"}""")]
    [InlineData("""{"client_name":"App","redirect_uris":["https://app.test/cb"],"token_endpoint_auth_method":"client_secret_basic"}""")]
    public void Dcr_RejectsBadMetadata(string json)
    {
        var error = Assert.Throws<OAuthException>(() => ClientRegistration.Validate(Json(json), 1, () => "id"));
        Assert.Equal("invalid_client_metadata", error.Error);
    }

    [Fact]
    public async Task MetadataClient_FetchedAndCachedPerCacheHeaders()
    {
        const string clientId = "https://client.example/app.json";
        using var h = OAuthHarness.Create((request, _) =>
        {
            var response = Http.Json($$"""{"client_id":"{{clientId}}","client_name":"Metadata Client","redirect_uris":["https://client.example/cb"]}""");
            response.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxAge = TimeSpan.FromSeconds(60) };
            return response;
        });
        var registry = CreateRegistry(h);

        var first = await registry.ResolveAsync(clientId);
        Assert.NotNull(first);
        Assert.Equal("Metadata Client", first!.ClientName);
        Assert.Equal(["https://client.example/cb"], first.RedirectUris);
        Assert.Single(h.Handler.Requests);

        var second = await registry.ResolveAsync(clientId);
        Assert.NotNull(second);
        Assert.Single(h.Handler.Requests);

        h.Time.Advance(TimeSpan.FromSeconds(61));
        await registry.ResolveAsync(clientId);
        Assert.Equal(2, h.Handler.Requests.Count);
    }

    [Fact]
    public async Task MetadataClient_RejectsMismatchedClientId()
    {
        const string clientId = "https://client.example/app.json";
        using var h = OAuthHarness.Create((_, _) =>
            Http.Json("""{"client_id":"https://other.example/app.json","client_name":"Bad","redirect_uris":["https://client.example/cb"]}"""));
        var registry = CreateRegistry(h);
        Assert.Null(await registry.ResolveAsync(clientId));
    }

    [Fact]
    public async Task MetadataClient_RejectsNonJsonOrInvalidRedirect()
    {
        const string clientId = "https://client.example/app.json";
        using var h = OAuthHarness.Create((_, _) => Http.Text("not json"));
        Assert.Null(await CreateRegistry(h).ResolveAsync(clientId));

        using var h2 = OAuthHarness.Create((_, _) =>
            Http.Json($$"""{"client_id":"{{clientId}}","client_name":"Bad","redirect_uris":["http://evil.test/cb"]}"""));
        Assert.Null(await CreateRegistry(h2).ResolveAsync(clientId));
    }

    [Fact]
    public async Task MetadataClient_NoStoreIsNotCached()
    {
        const string clientId = "https://client.example/app.json";
        using var h = OAuthHarness.Create((_, _) =>
        {
            var response = Http.Json($$"""{"client_id":"{{clientId}}","client_name":"Client","redirect_uris":["https://client.example/cb"]}""");
            response.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
            return response;
        });
        var registry = CreateRegistry(h);
        await registry.ResolveAsync(clientId);
        await registry.ResolveAsync(clientId);
        Assert.Equal(2, h.Handler.Requests.Count);
    }

    [Fact]
    public async Task RegisteredClient_IsFoundInStore_AndUnknownIsNull()
    {
        using var h = OAuthHarness.Create();
        h.RegisterClient();
        var registry = CreateRegistry(h);
        var client = await registry.ResolveAsync("client-1");
        Assert.NotNull(client);
        Assert.Equal("Test Client", client!.ClientName);
        Assert.Null(await registry.ResolveAsync("missing"));
    }

    [Fact]
    public async Task MetadataClient_NonHttpsClientId_DoesNotFetch()
    {
        using var h = OAuthHarness.Create((_, _) => throw new InvalidOperationException("must not fetch"));
        Assert.Null(await CreateRegistry(h).ResolveAsync("http://client.example/app.json"));
    }

    private static ClientRegistry CreateRegistry(OAuthHarness h) =>
        new(new SingleHandlerHttpClientFactory(h.Handler), h.Store, h.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ClientRegistry>.Instance);
}
