using System.Net;
using System.Text.Json;
using MarvinMcp.Marvin;
using MarvinMcp.Tools;

namespace MarvinMcp.Tests;

public sealed class ToolTests
{
    [Fact]
    public async Task TestConnection_OkFalseOnAuthFailure_ReportsFullToken()
    {
        var ok = SessionKit.Create((_, _) => Http.Text("OK"), fullToken: "full");
        var okResult = await ok.Session.TestConnectionAsync();
        Assert.True(okResult.Ok);
        Assert.True(okResult.LimitedTokenValid);
        Assert.True(okResult.FullTokenConfigured);

        var bad = SessionKit.Create((_, _) => Http.Error(HttpStatusCode.Unauthorized));
        var badResult = await bad.Session.TestConnectionAsync();
        Assert.False(badResult.Ok);
        Assert.False(badResult.LimitedTokenValid);
        Assert.False(badResult.FullTokenConfigured);
    }

    [Fact]
    public async Task GetDueAndCompleted_UseEndpointsAndDefaults()
    {
        var kit = SessionKit.Create((_, _) => Http.Json("[]"));
        var due = await kit.Session.GetDueAsync(null, null, null);
        Assert.Equal("2026-12-15", due.By);
        Assert.Equal("?by=2026-12-15", kit.Handler.Requests[0].Query);
        Assert.StartsWith("https://marvin.test/api/dueItems", kit.Handler.Requests[0].Uri.AbsoluteUri);

        var completed = await kit.Session.GetCompletedAsync("2026-12-10", "full", null);
        Assert.Equal("2026-12-10", completed.Date);
        Assert.Equal("?date=2026-12-10", kit.Handler.Requests[1].Query);
        Assert.StartsWith("https://marvin.test/api/doneItems", kit.Handler.Requests[1].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task ReferenceLists_MapFields()
    {
        var kit = SessionKit.Create((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/categories" => Http.Json("""
                [
                  {"_id":"c1","title":"Work","parentId":"root","type":"category","color":"#111","icon":"folder"},
                  {"_id":"p1","title":"Project","parentId":"c1","type":"project","color":"#222","icon":"star"},
                  {"_id":"p2","title":"Typed","parentId":"","color":null}
                ]
                """),
            "/api/labels" => Http.Json("""[{"_id":"l1","title":"Home","groupId":"g1","color":"#333","icon":"house"},{"_id":"l2","title":"Solo","groupId":""}]"""),
            "/api/goals" => Http.Json("""[{"_id":"g1","title":"Goal","status":"active","parentId":"root","dueDate":"2027-01-01","importance":4,"difficulty":2}]"""),
            "/api/todayTimeBlocks" => Http.Json("""[{"_id":"b1","title":"Deep work","time":"09:00","duration":90,"isSection":false,"note":"n"}]"""),
            _ => Http.Json("[]"),
        });

        var categories = await kit.Session.ListCategoriesAsync();
        Assert.Equal(3, categories.Items.Count);
        Assert.Equal(new CategoryView("c1", "Work", null, "category", "#111", "folder"), categories.Items[0]);
        Assert.Equal(new CategoryView("p1", "Project", "c1", "project", "#222", "star"), categories.Items[1]);
        Assert.Equal(new CategoryView("p2", "Typed", null, "project", null, null), categories.Items[2]);

        var labels = await kit.Session.ListLabelsAsync();
        Assert.Equal(new LabelView("l1", "Home", "g1", "#333", "house"), labels.Items[0]);
        Assert.Equal(new LabelView("l2", "Solo", null, null, null), labels.Items[1]);

        var goals = await kit.Session.ListGoalsAsync();
        Assert.Equal(new GoalView("g1", "Goal", "active", null, "2027-01-01", 4, 2), goals.Items[0]);

        var blocks = await kit.Session.ListTimeBlocksAsync("2026-12-20");
        Assert.Equal("2026-12-20", blocks.Date);
        Assert.Equal(new TimeBlockView("b1", "Deep work", "09:00", 90, false, "n"), blocks.Items[0]);
        Assert.Contains(kit.Handler.Requests, r => r.Path == "/api/todayTimeBlocks" && r.Query == "?date=2026-12-20");
    }

    [Fact]
    public async Task TrackedItem_AndTrackInfo_MapShapes()
    {
        var empty = SessionKit.Create((_, _) => Http.Empty(HttpStatusCode.NoContent));
        Assert.Null((await empty.Session.GetTrackedItemAsync()).Item);

        var tracked = SessionKit.Create((_, _) => Http.Json("""{"_id":"t1","db":"Tasks","title":"Deep work"}"""));
        Assert.Equal(new TrackedItemView("t1", "Tasks", "Deep work"), (await tracked.Session.GetTrackedItemAsync()).Item);

        var kit = SessionKit.Create((request, _) => request.RequestUri!.AbsolutePath == "/api/tracks"
            ? Http.Json("""[{"taskId":"t1","times":[1000,2000]},{"taskId":"t2","times":null}]""")
            : Http.Json("[]"));

        var byIds = await kit.Session.GetTrackInfoAsync(["t1", "t2"], null);
        Assert.Equal(2, byIds.Tracks.Count);
        Assert.Equal([1000L, 2000L], byIds.Tracks[0].Times);
        Assert.Empty(byIds.Tracks[1].Times);
        Assert.Equal("t1", kit.Handler.Requests[0].Json().GetProperty("taskIds")[0].GetString());

        var byDate = await kit.Session.GetTrackInfoAsync(null, "2026-12-15");
        Assert.Equal("2026-12-15", kit.Handler.Requests[1].Json().GetProperty("date").GetString());

        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.GetTrackInfoAsync(["t1"], "2026-12-15"))).Code);
        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.GetTrackInfoAsync(null, null))).Code);
        var tooMany = Enumerable.Range(0, 101).Select(i => $"t{i}").ToArray();
        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.GetTrackInfoAsync(tooMany, null))).Code);
        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.GetTrackInfoAsync([" "], null))).Code);
    }

    [Fact]
    public async Task GetDoc_NeedsFullToken_AndReturnsRawDocument()
    {
        var limited = SessionKit.Create((_, _) => Http.Json("""{"_id":"d1"}"""));
        var error = await Assert.ThrowsAsync<ToolException>(() => limited.Session.GetDocAsync("d1"));
        Assert.Equal("full_access_required", error.Code);
        Assert.Empty(limited.Handler.Requests);

        var full = SessionKit.Create((_, _) => Http.Json("""{"_id":"d1","nested":{"x":1}}"""), fullToken: "full-token");
        var result = await full.Session.GetDocAsync("d1");
        Assert.Equal(1, result.Doc.GetProperty("nested").GetProperty("x").GetInt32());

        var missing = SessionKit.Create((_, _) => Http.Json("""{"error":"not_found"}"""), fullToken: "full-token");
        Assert.Equal("not_found", (await Assert.ThrowsAsync<ToolException>(() => missing.Session.GetDocAsync("gone"))).Code);

        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => full.Session.GetDocAsync(" "))).Code);
    }

    [Fact]
    public async Task CompleteTask_SendsConfiguredOffsetAndOverrides()
    {
        var kit = SessionKit.Create((_, _) => Http.Empty(HttpStatusCode.OK), offset: 60);
        var result = await kit.Session.CompleteTaskAsync("t1", null);
        Assert.True(result.Ok);
        Assert.Equal("t1", result.Id);
        var first = kit.Handler.Requests[0].Json();
        Assert.Equal("t1", first.GetProperty("itemId").GetString());
        Assert.Equal(60, first.GetProperty("timeZoneOffset").GetInt32());

        await kit.Session.CompleteTaskAsync("t2", 0);
        Assert.Equal(0, kit.Handler.Requests[1].Json().GetProperty("timeZoneOffset").GetInt32());

        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.CompleteTaskAsync(" ", null))).Code);
        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.CompleteTaskAsync("t3", 900))).Code);
        Assert.Equal("invalid_value", (await Assert.ThrowsAsync<ToolException>(() => kit.Session.CompleteTaskAsync("t3", -841))).Code);
    }

    [Fact]
    public async Task CompleteTask_ProjectRejectionBecomesClearTaskOnlyError()
    {
        var kit = SessionKit.Create((_, _) => Http.Error(HttpStatusCode.BadRequest, """{"error":"projects cannot be marked done"}"""));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.CompleteTaskAsync("p1", null));
        Assert.Equal("invalid_request", error.Code);
        Assert.Contains("tasks only", error.Message);
    }

    [Fact]
    public async Task Braindump_SplitsLines_ResolvesLabels_AndSendsCommonFields()
    {
        var created = 0;
        var kit = SessionKit.Create((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/labels" => Http.Json("""[{"_id":"l1","title":"Home"},{"_id":"l2","title":"Errand"}]"""),
            "/api/addTask" => Http.Json($$"""{"_id":"new-{{++created}}"}"""),
            _ => Http.Error(HttpStatusCode.NotFound),
        }, offset: 60);

        var result = await kit.Session.BraindumpAsync("First\r\n\r\n  Second  \nThird", "proj-1", "2026-12-20", ["home", "ERRAND"]);

        Assert.Equal(3, result.Requested);
        Assert.Equal(3, result.Created.Count);
        Assert.Null(result.Failed);
        Assert.Empty(result.NotAttempted);
        Assert.Equal(new BraindumpCreated(1, "First", "new-1"), result.Created[0]);
        Assert.Equal(new BraindumpCreated(3, "Third", "new-3"), result.Created[2]);

        Assert.Equal(4, kit.Handler.Requests.Count);
        Assert.Equal("/api/labels", kit.Handler.Requests[0].Path);
        for (var i = 0; i < 3; i++)
        {
            var request = kit.Handler.Requests[i + 1];
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/addTask", request.Path);
            Assert.Equal("false", request.Header("X-Auto-Complete"));
            var json = request.Json();
            Assert.Equal(new[] { "First", "Second", "Third" }[i], json.GetProperty("title").GetString());
            Assert.Equal(60, json.GetProperty("timeZoneOffset").GetInt32());
            Assert.Equal("2026-12-20", json.GetProperty("day").GetString());
            Assert.Equal("proj-1", json.GetProperty("parentId").GetString());
            Assert.Equal(["l1", "l2"], json.GetProperty("labelIds").EnumerateArray().Select(x => x.GetString()));
        }
    }

    [Fact]
    public async Task Braindump_Defaults_SendOnlyTitleAndOffset()
    {
        var kit = SessionKit.Create((_, _) => Http.Json("{}"));
        var result = await kit.Session.BraindumpAsync("One\nTwo", null, null, null);
        Assert.Equal(2, result.Created.Count);
        Assert.Null(result.Created[0].Id);
        Assert.Equal(2, kit.Handler.Requests.Count);
        var json = kit.Handler.Requests[0].Json();
        Assert.Equal("One", json.GetProperty("title").GetString());
        Assert.Equal(0, json.GetProperty("timeZoneOffset").GetInt32());
        Assert.False(json.TryGetProperty("day", out _));
        Assert.False(json.TryGetProperty("parentId", out _));
        Assert.False(json.TryGetProperty("labelIds", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n \r\n ")]
    public async Task Braindump_RejectsEmptyText_BeforeAnyRequest(string text)
    {
        var kit = SessionKit.Create((_, _) => Http.Json("{}"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.BraindumpAsync(text, null, null, null));
        Assert.Equal("invalid_value", error.Code);
        Assert.Empty(kit.Handler.Requests);
    }

    [Fact]
    public async Task Braindump_LimitsToTenTasksPerCall()
    {
        var text = string.Join('\n', Enumerable.Range(1, 11).Select(i => $"Task {i}"));
        var kit = SessionKit.Create((_, _) => Http.Json("{}"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.BraindumpAsync(text, null, null, null));
        Assert.Equal("invalid_value", error.Code);
        Assert.Contains("10", error.Message);
        Assert.Empty(kit.Handler.Requests);
    }

    [Fact]
    public async Task Braindump_RejectsBadDayBeforeCreating()
    {
        var kit = SessionKit.Create((_, _) => Http.Json("{}"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.BraindumpAsync("One", null, "20-12-2026", null));
        Assert.Equal("invalid_value", error.Code);
        Assert.Empty(kit.Handler.Requests);
    }

    [Fact]
    public async Task Braindump_UnknownLabelFailsBeforeCreating_WithSuggestion()
    {
        var kit = SessionKit.Create((request, _) => request.RequestUri!.AbsolutePath == "/api/labels"
            ? Http.Json("""[{"_id":"l1","title":"Home"},{"_id":"l2","title":"Errand"}]""")
            : Http.Json("{}"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.BraindumpAsync("One\nTwo", null, null, ["Hom"]));
        Assert.Equal("unknown_label", error.Code);
        Assert.Contains("Closest names", error.Message);
        Assert.Contains("Home", error.Message);
        Assert.Contains("never creates", error.Message);
        Assert.DoesNotContain(kit.Handler.Requests, r => r.Path == "/api/addTask");
    }

    [Fact]
    public async Task Braindump_AmbiguousLabelFails()
    {
        var kit = SessionKit.Create((request, _) => request.RequestUri!.AbsolutePath == "/api/labels"
            ? Http.Json("""[{"_id":"l1","title":"Home"},{"_id":"l2","title":"home"}]""")
            : Http.Json("{}"));
        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.BraindumpAsync("One", null, null, ["HOME"]));
        Assert.Equal("ambiguous_label", error.Code);
        Assert.DoesNotContain(kit.Handler.Requests, r => r.Path == "/api/addTask");
    }

    [Fact]
    public async Task Braindump_StopsOnFailure_ReportsCreatedAndNotAttempted()
    {
        var calls = 0;
        var kit = SessionKit.Create((request, _) => request.RequestUri!.AbsolutePath == "/api/addTask"
            ? (++calls == 2 ? Http.Error(HttpStatusCode.InternalServerError) : Http.Json($$"""{"_id":"id-{{calls}}"}"""))
            : Http.Json("{}"));

        var result = await kit.Session.BraindumpAsync("First\nSecond\nThird\nFourth", null, null, null);
        Assert.Equal(4, result.Requested);
        Assert.Single(result.Created);
        Assert.Equal(1, result.Created[0].Index);
        Assert.NotNull(result.Failed);
        Assert.Equal(2, result.Failed!.Index);
        Assert.Equal("Second", result.Failed.Title);
        Assert.Equal("upstream_error", result.Failed.Code);
        Assert.Equal(["Third", "Fourth"], result.NotAttempted);
        Assert.Equal(2, kit.Handler.Requests.Count);

        var firstFails = SessionKit.Create((_, _) => Http.Error(HttpStatusCode.Unauthorized));
        var failed = await firstFails.Session.BraindumpAsync("One\nTwo", null, null, null);
        Assert.Empty(failed.Created);
        Assert.Equal("marvin_auth_failed", failed.Failed!.Code);
        Assert.Equal(1, failed.Failed.Index);
        Assert.Equal(["Two"], failed.NotAttempted);
        Assert.Single(firstFails.Handler.Requests);
    }

    [Fact]
    public async Task Braindump_ReportsRateLimitAsFailureWithRemainingTasks()
    {
        var kit = SessionKit.Create((_, _) => Http.Json("{}"), dailyLimit: 1);
        var result = await kit.Session.BraindumpAsync("One\nTwo\nThree", null, null, null);
        Assert.Single(result.Created);
        Assert.Equal("rate_limited", result.Failed!.Code);
        Assert.Equal(2, result.Failed.Index);
        Assert.Equal(["Three"], result.NotAttempted);
        Assert.Single(kit.Handler.Requests);
    }
}
