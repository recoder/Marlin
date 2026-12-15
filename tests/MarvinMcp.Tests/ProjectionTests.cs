using System.Text;
using System.Text.Json;
using MarvinMcp.Marvin;
using MarvinMcp.Tools;

namespace MarvinMcp.Tests;

public sealed class ProjectionTests
{
    private static JsonElement Raw(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static SettingsSnapshot Settings(params (string Id, string Title)[] sections)
    {
        var map = sections.ToDictionary(x => x.Id, x => x.Title, StringComparer.Ordinal);
        return new SettingsSnapshot(true, map, null);
    }

    private static ProjectionContext Ctx(
        bool full = false,
        int? maxDepth = 1,
        IReadOnlyDictionary<string, string>? labels = null,
        SettingsSnapshot? settings = null) => new()
    {
        Full = full,
        MaxDepth = maxDepth,
        LabelNames = labels ?? new Dictionary<string, string>(),
        Settings = settings ?? Settings(),
    };

    private static JsonElement Serialize(ItemView view, bool brief) =>
        JsonSerializer.SerializeToElement(view with { Brief = brief }, ToolJson.Options);

    [Fact]
    public void Project_MapsBaseFieldsAndAllMetadata()
    {
        var view = ItemProjector.Project(
            Raw("""
                {
                  "_id": "t1", "db": "Tasks", "title": "Task one", "done": false,
                  "parentId": "unassigned", "day": "2026-12-15", "note": "hello", "recurring": true,
                  "dueDate": "2026-12-20", "startDate": "2026-12-14", "endDate": "",
                  "plannedWeek": "2026-12-14", "plannedMonth": "2026-12", "reviewDate": "2026-12-19",
                  "labelIds": ["l1", "l2", "unknown", "l1"],
                  "isStarred": 2, "isFrogged": 3, "isUrgent": 4, "mentalWeight": 2,
                  "energyAmount": 2, "focusLevel": 1, "isPhysical": true, "taskSize": 5,
                  "dailySection": "Evening", "bonusSection": "Bonus", "customSection": "sec1",
                  "timeEstimate": 5400000, "backburner": true, "orbit": true,
                  "itemSnoozeTime": 1765800000000, "permaSnoozeTime": "09:30"
                }
                """),
            Ctx(labels: new Dictionary<string, string> { ["l1"] = "Home", ["l2"] = "Work" }, settings: Settings(("sec1", "Side quests"))));

        Assert.Equal("t1", view.Id);
        Assert.Equal("task", view.Kind);
        Assert.Equal("Task one", view.Title);
        Assert.False(view.Done);
        Assert.Null(view.ParentId);
        Assert.Equal("2026-12-15", view.Day);
        Assert.Equal("hello", view.Note);
        Assert.True(view.Recurring);
        Assert.Equal(["Home", "Work"], view.Labels);
        Assert.Equal("p2", view.Priority);
        Assert.Equal("extremely urgent", view.Urgency);
        Assert.Equal("weighing on me", view.MentalWeight);
        Assert.Equal("a lot", view.Dread);
        Assert.Equal("high", view.Energy);
        Assert.Equal("low", view.Focus);
        Assert.True(view.Physical);
        Assert.Equal("XL", view.TaskSize);
        Assert.Equal("Evening", view.DailySection);
        Assert.Equal("Bonus", view.BonusSection);
        Assert.Equal("Side quests", view.CustomSection);
        Assert.Equal("2026-12-14", view.PlannedWeek);
        Assert.Equal("2026-12", view.PlannedMonth);
        Assert.Equal("2026-12-19", view.ReviewDate);
        Assert.Equal("2026-12-14", view.StartDate);
        Assert.Null(view.EndDate);
        Assert.Equal("2026-12-20", view.DueDate);
        Assert.Equal(90, view.TimeEstimateMinutes);
        Assert.True(view.Backburner);
        Assert.True(view.Orbit);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1765800000000).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"), view.SnoozeUntil);
        Assert.Equal("09:30", view.PermaSnoozeTime);
    }

    [Fact]
    public void Project_UnsetAndSentinelValuesBecomeNull()
    {
        var view = ItemProjector.Project(
            Raw("""
                {
                  "_id": "t2", "db": "Tasks", "title": "Minimal", "parentId": "", "day": "unassigned",
                  "dueDate": "", "timeEstimate": 0, "isStarred": 0, "isFrogged": false,
                  "permaSnoozeTime": "0", "dailySection": "", "bonusSection": "What", "customSection": "0",
                  "itemSnoozeTime": 0, "isPhysical": false, "backburner": false, "orbit": false
                }
                """),
            Ctx());

        Assert.Null(view.ParentId);
        Assert.Null(view.Day);
        Assert.Null(view.DueDate);
        Assert.Null(view.TimeEstimateMinutes);
        Assert.Null(view.Priority);
        Assert.Null(view.Dread);
        Assert.Null(view.PermaSnoozeTime);
        Assert.Null(view.DailySection);
        Assert.Null(view.BonusSection);
        Assert.Null(view.CustomSection);
        Assert.Null(view.SnoozeUntil);
        Assert.Null(view.Physical);
        Assert.Null(view.Backburner);
        Assert.Null(view.Orbit);
        Assert.Null(view.Labels);
        Assert.Equal("", view.Note);
    }

    [Fact]
    public void Project_MapsPrioritiesForTasksAndProjects()
    {
        static string Task(string isStarred) => $$"""{"_id":"t","db":"Tasks","title":"T","isStarred":{{isStarred}}}""";
        static string Project(string priority, string? isStarred = null) =>
            $$"""{"_id":"p","db":"Categories","type":"project","title":"P","priority":{{(priority.StartsWith('"') ? priority : $"\"{priority}\"")}}{{(isStarred is null ? "" : $",\"isStarred\":{isStarred}")}}}""";

        Assert.Equal("p1", ItemProjector.Project(Raw(Task("3")), Ctx()).Priority);
        Assert.Equal("p2", ItemProjector.Project(Raw(Task("2")), Ctx()).Priority);
        Assert.Equal("p3", ItemProjector.Project(Raw(Task("1")), Ctx()).Priority);
        Assert.Equal("low", ItemProjector.Project(Raw(Task("-1")), Ctx()).Priority);
        Assert.Null(ItemProjector.Project(Raw(Task("0")), Ctx()).Priority);
        Assert.Null(ItemProjector.Project(Raw(Task("false")), Ctx()).Priority);
        Assert.Equal("p1", ItemProjector.Project(Raw(Task("\"3\"")), Ctx()).Priority);

        var high = ItemProjector.Project(Raw(Project("high")), Ctx());
        Assert.Equal("project", high.Kind);
        Assert.Equal("p1", high.Priority);
        Assert.Equal("p2", ItemProjector.Project(Raw(Project("mid")), Ctx()).Priority);
        Assert.Equal("p3", ItemProjector.Project(Raw(Project("low")), Ctx()).Priority);
        Assert.Null(ItemProjector.Project(Raw(Project("")), Ctx()).Priority);
        Assert.Null(ItemProjector.Project(Raw(Project("", "-1")), Ctx()).Priority);
    }

    [Fact]
    public void MetadataMap_UsesAppNames()
    {
        Assert.Equal("somewhat urgent", MetadataMap.Urgency(1));
        Assert.Equal("urgent", MetadataMap.Urgency(2));
        Assert.Equal("very urgent", MetadataMap.Urgency(3));
        Assert.Equal("extremely urgent", MetadataMap.Urgency(4));
        Assert.Null(MetadataMap.Urgency(0));
        Assert.Null(MetadataMap.Urgency(5));

        Assert.Equal("on my mind", MetadataMap.MentalWeight(1));
        Assert.Equal("weighing on me", MetadataMap.MentalWeight(2));
        Assert.Equal("heavy weight", MetadataMap.MentalWeight(3));
        Assert.Equal("overwhelming", MetadataMap.MentalWeight(4));
        Assert.Null(MetadataMap.MentalWeight(null));

        Assert.Equal("a little", MetadataMap.Dread(1));
        Assert.Equal("dread", MetadataMap.Dread(2));
        Assert.Equal("a lot", MetadataMap.Dread(3));
        Assert.Equal("toxic", MetadataMap.Dread(4));
        Assert.Null(MetadataMap.Dread(7));

        Assert.Equal("XS", MetadataMap.TaskSize(1));
        Assert.Equal("S", MetadataMap.TaskSize(2));
        Assert.Equal("M", MetadataMap.TaskSize(3));
        Assert.Equal("L", MetadataMap.TaskSize(4));
        Assert.Equal("XL", MetadataMap.TaskSize(5));
        Assert.Null(MetadataMap.TaskSize(6));

        Assert.Equal("low", MetadataMap.Energy(1));
        Assert.Equal("high", MetadataMap.Energy(2));
        Assert.Null(MetadataMap.Energy(3));
        Assert.Equal("high", MetadataMap.Focus(2));
        Assert.Null(MetadataMap.Focus(null));
    }

    [Fact]
    public void Json_BriefOmitsUnsetMetadata_FullIncludesNullsAndEmptyLabels()
    {
        var full = ItemProjector.Project(
            Raw("""
                {"_id":"t1","db":"Tasks","title":"With labels","labelIds":["l1"],"isPhysical":true,"isStarred":3}
                """),
            Ctx(full: true, labels: new Dictionary<string, string> { ["l1"] = "Home" }));
        var fullJson = Serialize(full, brief: false);
        foreach (var key in new[]
        {
            "id", "kind", "title", "done", "parentId", "day", "note", "recurring",
            "labels", "priority", "urgency", "mentalWeight", "dread", "energy", "focus", "physical",
            "taskSize", "dailySection", "bonusSection", "customSection", "plannedWeek", "plannedMonth",
            "reviewDate", "startDate", "endDate", "dueDate", "timeEstimateMinutes", "backburner", "orbit",
            "snoozeUntil", "permaSnoozeTime",
        })
        {
            Assert.True(fullJson.TryGetProperty(key, out _), $"full view lacks {key}");
        }
        Assert.Equal(["Home"], fullJson.GetProperty("labels").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("p1", fullJson.GetProperty("priority").GetString());
        Assert.Equal(JsonValueKind.Null, fullJson.GetProperty("urgency").ValueKind);
        Assert.Equal(JsonValueKind.Null, fullJson.GetProperty("dueDate").ValueKind);
        Assert.True(fullJson.GetProperty("physical").GetBoolean());
        Assert.False(fullJson.GetProperty("backburner").GetBoolean());
        Assert.False(fullJson.GetProperty("orbit").GetBoolean());

        var briefJson = Serialize(full, brief: true);
        Assert.Equal("t1", briefJson.GetProperty("id").GetString());
        Assert.Equal("With labels", briefJson.GetProperty("title").GetString());
        Assert.Equal("Home", briefJson.GetProperty("labels")[0].GetString());
        Assert.True(briefJson.GetProperty("physical").GetBoolean());
        Assert.False(briefJson.TryGetProperty("urgency", out _));
        Assert.False(briefJson.TryGetProperty("dueDate", out _));
        Assert.False(briefJson.TryGetProperty("backburner", out _));
        Assert.False(briefJson.TryGetProperty("orbit", out _));
        Assert.False(briefJson.TryGetProperty("customSection", out _));
        Assert.False(briefJson.TryGetProperty("children", out _));

        var emptyFull = Serialize(ItemProjector.Project(Raw("""{"_id":"t2","db":"Tasks","title":"Plain"}"""), Ctx(full: true)), brief: false);
        Assert.Equal(JsonValueKind.Array, emptyFull.GetProperty("labels").ValueKind);
        Assert.Equal(0, emptyFull.GetProperty("labels").GetArrayLength());
        Assert.False(emptyFull.GetProperty("physical").GetBoolean());

        var emptyBrief = Serialize(ItemProjector.Project(Raw("""{"_id":"t2","db":"Tasks","title":"Plain"}"""), Ctx()), brief: true);
        Assert.False(emptyBrief.TryGetProperty("labels", out _));
        Assert.False(emptyBrief.TryGetProperty("physical", out _));
        Assert.Equal(JsonValueKind.Null, emptyBrief.GetProperty("day").ValueKind);
        Assert.Equal(JsonValueKind.Null, emptyBrief.GetProperty("parentId").ValueKind);
    }

    [Fact]
    public async Task Build_DepthOne_DoesNotLoadChildren()
    {
        var roots = new[] { Raw("""{"_id":"p1","db":"Categories","type":"project","title":"Project"}""") };
        var calls = 0;
        var result = await ItemProjector.BuildAsync(
            roots,
            Ctx(maxDepth: 1),
            (_, _) =>
            {
                calls++;
                return Task.FromResult<IReadOnlyList<JsonElement>>([]);
            },
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Null(result.Items[0].Children);
        Assert.Equal(0, calls);
        Assert.False(result.Truncated);
    }

    [Fact]
    public async Task Build_DepthN_LoadsOnlyProjectsUpToTheLimit()
    {
        static JsonElement TaskItem(string id) => Raw($$"""{"_id":"{{id}}","db":"Tasks","title":"{{id}}"}""");
        static JsonElement ProjectItem(string id) => Raw($$"""{"_id":"{{id}}","db":"Categories","type":"project","title":"{{id}}"}""");

        var roots = new[] { ProjectItem("p1"), TaskItem("t1") };
        var loaded = new List<string>();
        IReadOnlyList<JsonElement> Children(string id)
        {
            loaded.Add(id);
            return id switch
            {
                "p1" => [ProjectItem("p2"), TaskItem("t2")],
                "p2" => [TaskItem("t3")],
                _ => [],
            };
        }

        var depth2 = await ItemProjector.BuildAsync(roots, Ctx(maxDepth: 2), (id, _) => Task.FromResult(Children(id)), CancellationToken.None);
        Assert.Equal(["p1"], loaded);
        Assert.Equal(2, depth2.Items.Count);
        Assert.Equal("p2", depth2.Items[0].Children![0].Id);
        Assert.Equal("t2", depth2.Items[0].Children![1].Id);
        Assert.Null(depth2.Items[0].Children![0].Children);
        Assert.Null(depth2.Items[1].Children);

        loaded.Clear();
        var all = await ItemProjector.BuildAsync(roots, Ctx(maxDepth: null), (id, _) => Task.FromResult(Children(id)), CancellationToken.None);
        Assert.Equal(["p1", "p2"], loaded);
        Assert.Equal("t3", all.Items[0].Children![0].Children![0].Id);
    }

    [Fact]
    public async Task Build_CapsTheTreeAt200Items()
    {
        var roots = Enumerable.Range(0, 201)
            .Select(i => Raw($$"""{"_id":"t{{i}}","db":"Tasks","title":"T{{i}}"}"""))
            .ToList();
        var result = await ItemProjector.BuildAsync(roots, Ctx(), (_, _) => Task.FromResult<IReadOnlyList<JsonElement>>([]), CancellationToken.None);
        Assert.Equal(200, result.Items.Count);
        Assert.True(result.Truncated);

        var project = Raw("""{"_id":"p","db":"Categories","type":"project","title":"P"}""");
        var manyChildren = Enumerable.Range(0, 250)
            .Select(i => Raw($$"""{"_id":"c{{i}}","db":"Tasks","title":"C{{i}}"}"""))
            .ToList();
        var nested = await ItemProjector.BuildAsync(
            [project],
            Ctx(maxDepth: null),
            (_, _) => Task.FromResult<IReadOnlyList<JsonElement>>(manyChildren),
            CancellationToken.None);
        Assert.True(nested.Truncated);
        Assert.Equal(199, nested.Items[0].Children!.Count);
    }

    [Fact]
    public void ParseProjection_DefaultsAndValidation()
    {
        var kit = SessionKit.Create((_, _) => Http.Json("[]"));
        var session = kit.Session;

        var defaults = session.ParseProjection(null, null);
        Assert.True(defaults.Brief);
        Assert.Equal(1, defaults.MaxDepth);

        var full = session.ParseProjection("full", JsonDocument.Parse("2").RootElement);
        Assert.False(full.Brief);
        Assert.Equal(2, full.MaxDepth);

        var all = session.ParseProjection("brief", JsonDocument.Parse("\"all\"").RootElement);
        Assert.Null(all.MaxDepth);

        var explicitNull = session.ParseProjection(null, JsonDocument.Parse("null").RootElement);
        Assert.Equal(1, explicitNull.MaxDepth);

        Assert.Equal("invalid_value", Assert.Throws<ToolException>(() => session.ParseProjection("standard", null)).Code);
        foreach (var bad in new[] { "0", "-1", "1.5", "\"2\"", "\"everything\"", "true" })
        {
            var error = Assert.Throws<ToolException>(() => session.ParseProjection(null, JsonDocument.Parse(bad).RootElement));
            Assert.Equal("invalid_value", error.Code);
        }
    }

    [Fact]
    public async Task GetToday_DefaultsDateFromLocalOffset_AndValidatesDates()
    {
        var handler = (HttpRequestMessage _, string? _) => Http.Json("[]");

        var utc = SessionKit.Create(handler, offset: 0, now: new DateTimeOffset(2026, 12, 15, 23, 30, 0, TimeSpan.Zero));
        var result = await utc.Session.GetTodayAsync(null, null, null);
        Assert.Equal("2026-12-15", result.Date);
        Assert.Equal("?date=2026-12-15", utc.Handler.Requests[0].Query);

        var plus = SessionKit.Create(handler, offset: 60, now: new DateTimeOffset(2026, 12, 15, 23, 30, 0, TimeSpan.Zero));
        var shifted = await plus.Session.GetTodayAsync(null, null, null);
        Assert.Equal("2026-12-16", shifted.Date);
        Assert.Equal("?date=2026-12-16", plus.Handler.Requests[0].Query);

        var error = await Assert.ThrowsAsync<ToolException>(() => plus.Session.GetTodayAsync("2026-02-31", null, null));
        Assert.Equal("invalid_value", error.Code);
        Assert.Contains("YYYY-MM-DD", error.Message);
    }

    [Fact]
    public async Task GetToday_BriefAndFull_SettingsAndNotes()
    {
        const string labels = """[{"_id":"l1","title":"Home"}]""";
        const string customStructure = """{"val":[{"_id":"sec1","title":"Side quests"}]}""";
        static HttpResponseMessage Route(HttpRequestMessage request, string? _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/todayItems" => Http.Json("""[{"_id":"t1","db":"Tasks","title":"Task","labelIds":["l1"],"customSection":"sec1"}]"""),
            "/api/labels" => Http.Json(labels),
            "/api/doc" => Http.Json(customStructure),
            _ => Http.Error(System.Net.HttpStatusCode.NotFound),
        };

        var limited = SessionKit.Create(Route);
        var brief = await limited.Session.GetTodayAsync(null, "brief", null);
        var briefItem = Assert.Single(brief.Items);
        Assert.Equal(["Home"], briefItem.Labels);
        Assert.Equal("sec1", briefItem.CustomSection);
        Assert.False(brief.Truncated);
        Assert.NotNull(brief.Note);
        Assert.Contains("full access token", brief.Note);
        Assert.Equal(2, limited.Handler.Requests.Count);
        var briefJson = JsonSerializer.SerializeToElement(brief, ToolJson.Options);
        var itemJson = briefJson.GetProperty("items")[0];
        Assert.False(itemJson.TryGetProperty("priority", out _));

        var withFull = SessionKit.Create(Route, fullToken: "full-token");
        var full = await withFull.Session.GetTodayAsync(null, "full", null);
        var fullItem = Assert.Single(full.Items);
        Assert.Equal("Side quests", fullItem.CustomSection);
        Assert.Null(full.Note);
        Assert.Equal(3, withFull.Handler.Requests.Count);
        Assert.Contains(withFull.Handler.Requests, r => r.Path == "/api/doc" && r.Query == "?id=profile.strategySettings.customStructure");
        var fullJson = JsonSerializer.SerializeToElement(full, ToolJson.Options);
        Assert.Equal(JsonValueKind.Null, fullJson.GetProperty("items")[0].GetProperty("priority").ValueKind);
    }

    [Fact]
    public async Task GetToday_WithoutLabelsOrSections_CostsOneCall()
    {
        var kit = SessionKit.Create((_, _) => Http.Json("""[{"_id":"t1","db":"Tasks","title":"Task"}]"""));
        var result = await kit.Session.GetTodayAsync(null, null, null);
        Assert.Single(result.Items);
        Assert.Null(result.Note);
        Assert.Single(kit.Handler.Requests);
    }

    [Fact]
    public async Task GetChildren_Depth2_NestsChildren()
    {
        var kit = SessionKit.Create((request, _) => request.RequestUri!.Query switch
        {
            "?parentId=p1" => Http.Json("""[{"_id":"p2","db":"Categories","type":"project","title":"Sub"},{"_id":"t1","db":"Tasks","title":"One"}]"""),
            "?parentId=p2" => Http.Json("""[{"_id":"t2","db":"Tasks","title":"Two"}]"""),
            _ => Http.Json("[]"),
        });

        var result = await kit.Session.GetChildrenAsync("p1", "brief", JsonDocument.Parse("2").RootElement);
        Assert.Equal("p1", result.ParentId);
        Assert.Equal(2, result.Items.Count);
        var project = result.Items[0];
        Assert.Equal("project", project.Kind);
        var child = Assert.Single(project.Children!);
        Assert.Equal("t2", child.Id);
        Assert.Null(result.Items[1].Children);
        // Children of p1, children of p2, and the label list (depth > 1).
        Assert.Equal(3, kit.Handler.Requests.Count);
        Assert.Contains(kit.Handler.Requests, r => r.Path == "/api/labels");

        var error = await Assert.ThrowsAsync<ToolException>(() => kit.Session.GetChildrenAsync("  ", null, null));
        Assert.Equal("invalid_value", error.Code);
    }

    [Fact]
    public async Task GetToday_TruncationAddsNoteAndFlag()
    {
        var json = new StringBuilder("[");
        for (var i = 0; i < 201; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }
            json.Append($$"""{"_id":"t{{i}}","db":"Tasks","title":"T{{i}}"}""");
        }
        json.Append(']');
        var kit = SessionKit.Create((_, _) => Http.Json(json.ToString()));
        var result = await kit.Session.GetTodayAsync(null, null, null);
        Assert.Equal(200, result.Items.Count);
        Assert.True(result.Truncated);
        Assert.Contains("cut at 200", result.Note);
    }
}
