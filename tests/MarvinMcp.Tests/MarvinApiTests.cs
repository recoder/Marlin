using System.Net;
using System.Text.Json;
using MarvinMcp.Marvin;
using Microsoft.Extensions.Time.Testing;

namespace MarvinMcp.Tests;

public sealed class MarvinApiTests
{
    private sealed record ApiKit(MarvinApi Api, StubHandler Handler, FakeTimeProvider Time, AppConfig Config);

    private static ApiKit MakeApi(
        Func<HttpRequestMessage, string?, HttpResponseMessage> handler,
        string? fullToken = null,
        TimeSpan? cacheTtl = null,
        int dailyLimit = 1440)
    {
        var config = TestConfig.Create(cacheTtl: cacheTtl, dailyLimit: dailyLimit);
        var time = new FakeTimeProvider(TestConfig.Noon);
        var stub = new StubHandler(handler);
        var scheduler = new MarvinScheduler(time, config.MarvinMinRequestInterval, config.MarvinDailyQueryLimit, config.MarvinHttpTimeout, config.LocalOffset);
        var cache = new SingleFlightCache(time);
        var api = new MarvinApi(new HttpClient(stub), config, new ConnectionTokens("api-token", fullToken), scheduler, cache);
        return new ApiKit(api, stub, time, config);
    }

    [Fact]
    public async Task GetToday_SendsApiTokenAndAutoCompleteFalse()
    {
        var kit = MakeApi((_, _) => Http.Json("[]"));
        var result = await kit.Api.GetTodayAsync("2026-12-15");
        Assert.Equal(JsonValueKind.Array, result.ValueKind);

        var request = Assert.Single(kit.Handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://marvin.test/api/todayItems", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("?date=2026-12-15", request.Query);
        Assert.Equal("api-token", request.Header("X-API-Token"));
        Assert.Equal("false", request.Header("X-Auto-Complete"));
        Assert.False(request.HasHeader("X-Full-Access-Token"));
    }

    [Fact]
    public async Task GetDoc_UsesFullTokenOnly()
    {
        var kit = MakeApi((_, _) => Http.Json("""{"_id":"abc","title":"Doc"}"""), fullToken: "full-token");
        var doc = await kit.Api.GetDocAsync("abc");
        Assert.Equal("abc", doc.GetProperty("_id").GetString());

        var request = Assert.Single(kit.Handler.Requests);
        Assert.Equal("https://marvin.test/api/doc", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("?id=abc", request.Query);
        Assert.Equal("full-token", request.Header("X-Full-Access-Token"));
        Assert.False(request.HasHeader("X-API-Token"));
    }

    [Fact]
    public async Task FullAccessTool_WithoutFullToken_FailsBeforeRequest()
    {
        var kit = MakeApi((_, _) => Http.Json("{}"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Api.GetDocAsync("abc"));
        Assert.Equal("full_access_required", error.Code);
        Assert.Empty(kit.Handler.Requests);
    }

    [Fact]
    public async Task GetDoc_ErrorBodyBecomesNotFound()
    {
        var kit = MakeApi((_, _) => Http.Json("""{"error":"not_found","reason":"deleted"}"""), fullToken: "full");
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Api.GetDocAsync("gone"));
        Assert.Equal("not_found", error.Code);
    }

    [Fact]
    public async Task GetSetting_ErrorReturnsNull()
    {
        var kit = MakeApi((_, _) => Http.Json("""{"error":"not_found"}"""), fullToken: "full");
        Assert.Null(await kit.Api.GetSettingAsync("profile.strategySettings.customStructure"));
    }

    [Fact]
    public async Task QueryParameters_AreEscaped()
    {
        var kit = MakeApi((_, _) => Http.Json("[]"));
        await kit.Api.GetChildrenAsync("parent id&x");
        Assert.Equal("?parentId=parent%20id%26x", kit.Handler.Requests[0].Query);
    }

    [Fact]
    public async Task Errors_MapToToolErrors()
    {
        var auth = MakeApi((_, _) => Http.Error(HttpStatusCode.Unauthorized));
        var authError = await Assert.ThrowsAsync<ToolException>(() => auth.Api.GetTodayAsync("2026-12-15"));
        Assert.Equal("marvin_auth_failed", authError.Code);
        Assert.Contains("API token", authError.Message);

        var full = MakeApi((_, _) => Http.Error(HttpStatusCode.Forbidden), fullToken: "full");
        var fullError = await Assert.ThrowsAsync<ToolException>(() => full.Api.GetDocAsync("x"));
        Assert.Equal("marvin_auth_failed", fullError.Code);
        Assert.Contains("full access token", fullError.Message);

        var bad = MakeApi((_, _) => Http.Error(HttpStatusCode.BadRequest, """{"error":"bad field api-token"}"""));
        var badError = await Assert.ThrowsAsync<ToolException>(() => bad.Api.GetTodayAsync("2026-12-15"));
        Assert.Equal("invalid_request", badError.Code);
        Assert.Contains("bad field", badError.Message);
        Assert.DoesNotContain("api-token", badError.Message);

        var missing = MakeApi((_, _) => Http.Error(HttpStatusCode.NotFound));
        Assert.Equal("not_found", (await Assert.ThrowsAsync<ToolException>(() => missing.Api.GetTodayAsync("2026-12-15"))).Code);

        var limited = MakeApi((_, _) => Http.Error(HttpStatusCode.TooManyRequests));
        Assert.Equal("rate_limited", (await Assert.ThrowsAsync<ToolException>(() => limited.Api.GetTodayAsync("2026-12-15"))).Code);
    }

    [Fact]
    public async Task Get5xx_RetriesOnce_ThenSucceedsOrFails()
    {
        var calls = 0;
        var kit = MakeApi((_, _) => ++calls == 1 ? Http.Error(HttpStatusCode.InternalServerError) : Http.Json("[]"));
        var result = await kit.Api.GetTodayAsync("2026-12-15");
        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.Equal(2, kit.Handler.Requests.Count);

        var failing = MakeApi((_, _) => Http.Error(HttpStatusCode.BadGateway));
        var error = await Assert.ThrowsAsync<ToolException>(() => failing.Api.GetTodayAsync("2026-12-15"));
        Assert.Equal("upstream_error", error.Code);
        Assert.Equal(2, failing.Handler.Requests.Count);
    }

    [Fact]
    public async Task WriteEndpoints_AreNotRetriedOn5xx()
    {
        var kit = MakeApi((_, _) => Http.Error(HttpStatusCode.InternalServerError));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Api.AddTaskAsync(new Dictionary<string, object?> { ["title"] = "x" }));
        Assert.Equal("upstream_error", error.Code);
        Assert.Single(kit.Handler.Requests);
    }

    [Fact]
    public async Task NetworkErrors_ExplainWhetherAWriteMayHaveHappened()
    {
        var read = MakeApi((_, _) => throw new HttpRequestException("down"));
        var readError = await Assert.ThrowsAsync<ToolException>(() => read.Api.GetTodayAsync("2026-12-15"));
        Assert.Equal("upstream_unreachable", readError.Code);
        Assert.DoesNotContain("may or may not", readError.Message);

        var write = MakeApi((_, _) => throw new HttpRequestException("down"));
        var writeError = await Assert.ThrowsAsync<ToolException>(() => write.Api.AddTaskAsync(new Dictionary<string, object?> { ["title"] = "x" }));
        Assert.Equal("upstream_unreachable", writeError.Code);
        Assert.Contains("may or may not", writeError.Message);
        Assert.Contains("Check before you retry", writeError.Message);
    }

    [Fact]
    public async Task AddTask_SendsJsonWithDisabledAutocomplete_AndReadsOptionalId()
    {
        var kit = MakeApi((_, _) => Http.Json("""{"_id":"new-1"}"""));
        var id = await kit.Api.AddTaskAsync(new Dictionary<string, object?>
        {
            ["title"] = "Buy milk #notaproject",
            ["timeZoneOffset"] = 60,
        });
        Assert.Equal("new-1", id);

        var request = Assert.Single(kit.Handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://marvin.test/api/addTask", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("api-token", request.Header("X-API-Token"));
        Assert.Equal("false", request.Header("X-Auto-Complete"));
        var json = request.Json();
        Assert.Equal("Buy milk #notaproject", json.GetProperty("title").GetString());
        Assert.Equal(60, json.GetProperty("timeZoneOffset").GetInt32());
        Assert.False(json.TryGetProperty("day", out _));

        var noId = MakeApi((_, _) => Http.Text("OK"));
        Assert.Null(await noId.Api.AddTaskAsync(new Dictionary<string, object?> { ["title"] = "x" }));
    }

    [Fact]
    public async Task MarkDone_SendsItemIdAndOffset_AndMapsTaskOnlyError()
    {
        var kit = MakeApi((_, _) => Http.Empty(HttpStatusCode.OK));
        await kit.Api.MarkDoneAsync("task-1", 120);
        var request = Assert.Single(kit.Handler.Requests);
        Assert.Equal("https://marvin.test/api/markDone", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal(HttpMethod.Post, request.Method);
        var json = request.Json();
        Assert.Equal("task-1", json.GetProperty("itemId").GetString());
        Assert.Equal(120, json.GetProperty("timeZoneOffset").GetInt32());

        var bad = MakeApi((_, _) => Http.Error(HttpStatusCode.BadRequest, """{"error":"not a task"}"""));
        var error = await Assert.ThrowsAsync<ToolException>(() => bad.Api.MarkDoneAsync("project-1", 0));
        Assert.Equal("invalid_request", error.Code);
        Assert.Contains("tasks only", error.Message);
    }

    [Fact]
    public async Task TrackedItem_Empty204OrEmptyObject_ReturnsNull()
    {
        var empty = MakeApi((_, _) => Http.Empty(HttpStatusCode.NoContent));
        Assert.Null(await empty.Api.GetTrackedItemAsync());

        var emptyObject = MakeApi((_, _) => Http.Json("{}"));
        Assert.Null(await emptyObject.Api.GetTrackedItemAsync());

        var tracked = MakeApi((_, _) => Http.Json("""{"_id":"t1","db":"Tasks","title":"Work"}"""));
        var item = await tracked.Api.GetTrackedItemAsync();
        Assert.NotNull(item);
        Assert.Equal("Work", item!.Value.GetProperty("title").GetString());
    }

    [Fact]
    public async Task TrackInfo_PostsBody()
    {
        var kit = MakeApi((_, _) => Http.Json("""[{"taskId":"t1","times":[1,2]}]"""));
        var result = await kit.Api.GetTrackInfoAsync(new Dictionary<string, object?> { ["taskIds"] = new[] { "t1" } });
        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        var request = Assert.Single(kit.Handler.Requests);
        Assert.Equal("https://marvin.test/api/tracks", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("t1", request.Json().GetProperty("taskIds")[0].GetString());
    }

    [Fact]
    public async Task CachedLists_HitCacheUntilTtlEnds()
    {
        var kit = MakeApi((_, _) => Http.Json("""[{"_id":"l1","title":"at home"}]"""), cacheTtl: TimeSpan.FromSeconds(60));
        var first = await kit.Api.GetLabelsAsync();
        var second = await kit.Api.GetLabelsAsync();
        Assert.Equal("at home", first[0].GetProperty("title").GetString());
        Assert.Equal("at home", second[0].GetProperty("title").GetString());
        Assert.Single(kit.Handler.Requests);

        kit.Time.Advance(TimeSpan.FromSeconds(61));
        await kit.Api.GetLabelsAsync();
        Assert.Equal(2, kit.Handler.Requests.Count);
    }

    [Fact]
    public async Task DailyLimit_BecomesRateLimitedToolError()
    {
        var kit = MakeApi((_, _) => Http.Json("[]"), dailyLimit: 1);
        await kit.Api.GetTodayAsync("2026-12-15");
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Api.GetTodayAsync("2026-12-15"));
        Assert.Equal("rate_limited", error.Code);
        Assert.Contains("Daily requests remaining: 0", error.Message);
    }

    [Fact]
    public async Task UnreadableJson_BecomesUpstreamError()
    {
        var kit = MakeApi((_, _) => Http.Text("<html>oops</html>"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Api.GetTodayAsync("2026-12-15"));
        Assert.Equal("upstream_error", error.Code);
    }
}
