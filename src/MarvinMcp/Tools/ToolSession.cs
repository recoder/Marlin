using System.Globalization;
using System.Text.Json;
using MarvinMcp.Marvin;

namespace MarvinMcp.Tools;

public sealed record ProjectionInput(bool Brief, int? MaxDepth);

public sealed class ToolSession(
    MarvinApi api,
    AppConfig config,
    TimeProvider time,
    ConnectionTokens tokens,
    MarvinRuntime runtime)
{
    public const int MaxBraindumpLines = 10;
    public const int MaxTrackIds = 100;
    private const int MaxTreeItems = ItemProjector.MaxItems;

    private static readonly IReadOnlyDictionary<string, string> EmptyLabels = new Dictionary<string, string>();

    public DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().ToOffset(config.LocalOffset).DateTime);

    public async Task<TestConnectionResult> TestConnectionAsync(CancellationToken ct = default)
    {
        var ok = await api.TestAsync(ct).ConfigureAwait(false);
        return new TestConnectionResult(ok, ok, tokens.FullAccessToken is not null);
    }

    public async Task<DateItemsResult> GetTodayAsync(string? date, string? detail, JsonElement? depth, CancellationToken ct = default)
    {
        var day = ResolveDate(date);
        var projection = ParseProjection(detail, depth);
        var roots = JsonRead.Objects(await api.GetTodayAsync(day, ct).ConfigureAwait(false), "todayItems");
        var built = await BuildListAsync(roots, projection, ct).ConfigureAwait(false);
        return new DateItemsResult(day, built.Items, built.Truncated, built.Note);
    }

    public async Task<DueItemsResult> GetDueAsync(string? by, string? detail, JsonElement? depth, CancellationToken ct = default)
    {
        var date = ResolveDate(by, "by");
        var projection = ParseProjection(detail, depth);
        var roots = JsonRead.Objects(await api.GetDueAsync(date, ct).ConfigureAwait(false), "dueItems");
        var built = await BuildListAsync(roots, projection, ct).ConfigureAwait(false);
        return new DueItemsResult(date, built.Items, built.Truncated, built.Note);
    }

    public async Task<DateItemsResult> GetCompletedAsync(string? date, string? detail, JsonElement? depth, CancellationToken ct = default)
    {
        var day = ResolveDate(date);
        var projection = ParseProjection(detail, depth);
        var roots = JsonRead.Objects(await api.GetCompletedAsync(day, ct).ConfigureAwait(false), "doneItems");
        var built = await BuildListAsync(roots, projection, ct).ConfigureAwait(false);
        return new DateItemsResult(day, built.Items, built.Truncated, built.Note);
    }

    public async Task<ChildrenResult> GetChildrenAsync(string parentId, string? detail, JsonElement? depth, CancellationToken ct = default)
    {
        var parent = parentId?.Trim() ?? "";
        if (parent.Length == 0)
        {
            throw ToolErrors.InvalidValue("parentId is required. Use \"unassigned\" for Inbox items.");
        }
        var projection = ParseProjection(detail, depth);
        var roots = JsonRead.Objects(await api.GetChildrenAsync(parent, ct).ConfigureAwait(false), "children");
        var built = await BuildListAsync(roots, projection, ct).ConfigureAwait(false);
        return new ChildrenResult(parent, built.Items, built.Truncated, built.Note);
    }

    public async Task<ReferenceListResult<CategoryView>> ListCategoriesAsync(CancellationToken ct = default)
    {
        var root = await api.GetCategoriesAsync(ct).ConfigureAwait(false);
        var items = JsonRead.Objects(root, "categories").Select(raw =>
        {
            var type = JsonRead.Str(raw, "type");
            return new CategoryView(
                Id: JsonRead.Str(raw, "_id") ?? "",
                Title: JsonRead.Str(raw, "title") ?? "",
                ParentId: JsonRead.Ref(JsonRead.Str(raw, "parentId")),
                Kind: type == "category" ? "category" : "project",
                Color: JsonRead.Str(raw, "color"),
                Icon: JsonRead.Str(raw, "icon"));
        }).ToList();
        return new ReferenceListResult<CategoryView>(items);
    }

    public async Task<ReferenceListResult<LabelView>> ListLabelsAsync(CancellationToken ct = default)
    {
        var root = await api.GetLabelsAsync(ct).ConfigureAwait(false);
        var items = JsonRead.Objects(root, "labels").Select(raw => new LabelView(
            Id: JsonRead.Str(raw, "_id") ?? "",
            Title: JsonRead.Str(raw, "title") ?? "",
            GroupId: JsonRead.Ref(JsonRead.Str(raw, "groupId")),
            Color: JsonRead.Str(raw, "color"),
            Icon: JsonRead.Str(raw, "icon"))).ToList();
        return new ReferenceListResult<LabelView>(items);
    }

    public async Task<ReferenceListResult<GoalView>> ListGoalsAsync(CancellationToken ct = default)
    {
        var root = await api.GetGoalsAsync(ct).ConfigureAwait(false);
        var items = JsonRead.Objects(root, "goals").Select(raw => new GoalView(
            Id: JsonRead.Str(raw, "_id") ?? "",
            Title: JsonRead.Str(raw, "title") ?? "",
            Status: JsonRead.Str(raw, "status"),
            ParentId: JsonRead.Ref(JsonRead.Str(raw, "parentId")),
            DueDate: JsonRead.Day(JsonRead.Str(raw, "dueDate")),
            Importance: JsonRead.Int(raw, "importance"),
            Difficulty: JsonRead.Int(raw, "difficulty"))).ToList();
        return new ReferenceListResult<GoalView>(items);
    }

    public async Task<TimeBlocksResult> ListTimeBlocksAsync(string? date, CancellationToken ct = default)
    {
        var day = ResolveDate(date);
        var root = await api.GetTimeBlocksAsync(day, ct).ConfigureAwait(false);
        var items = JsonRead.Objects(root, "todayTimeBlocks").Select(raw => new TimeBlockView(
            Id: JsonRead.Str(raw, "_id") ?? "",
            Title: JsonRead.Str(raw, "title") ?? "",
            StartTime: JsonRead.Str(raw, "time"),
            DurationMinutes: JsonRead.Int(raw, "duration"),
            IsSection: JsonRead.Bool(raw, "isSection"),
            Note: JsonRead.Str(raw, "note"))).ToList();
        return new TimeBlocksResult(day, items);
    }

    public async Task<TrackedItemResult> GetTrackedItemAsync(CancellationToken ct = default)
    {
        var raw = await api.GetTrackedItemAsync(ct).ConfigureAwait(false);
        if (raw is not { } item)
        {
            return new TrackedItemResult(null);
        }
        return new TrackedItemResult(new TrackedItemView(
            JsonRead.Str(item, "_id") ?? "",
            JsonRead.Str(item, "db") ?? "",
            JsonRead.Str(item, "title") ?? ""));
    }

    public async Task<TracksResult> GetTrackInfoAsync(string[]? taskIds, string? date, CancellationToken ct = default)
    {
        var hasIds = taskIds is { Length: > 0 };
        if (hasIds && !string.IsNullOrWhiteSpace(date))
        {
            throw ToolErrors.InvalidValue("Give taskIds or date, not both.");
        }
        if (!hasIds && string.IsNullOrWhiteSpace(date))
        {
            throw ToolErrors.InvalidValue($"Give taskIds (up to {MaxTrackIds} IDs) or date.");
        }

        object body;
        if (hasIds)
        {
            if (taskIds!.Length > MaxTrackIds)
            {
                throw ToolErrors.InvalidValue($"taskIds can hold at most {MaxTrackIds} IDs.");
            }
            var ids = taskIds.Select(x => x?.Trim() ?? "").ToList();
            if (ids.Any(x => x.Length == 0))
            {
                throw ToolErrors.InvalidValue("taskIds must not contain empty values.");
            }
            body = new Dictionary<string, object?> { ["taskIds"] = ids };
        }
        else
        {
            body = new Dictionary<string, object?> { ["date"] = ResolveDate(date, "date") };
        }

        var root = await api.GetTrackInfoAsync(body, ct).ConfigureAwait(false);
        var tracks = new List<TrackView>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in root.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
            {
                var times = new List<long>();
                if (entry.TryGetProperty("times", out var rawTimes) && rawTimes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var value in rawTimes.EnumerateArray())
                    {
                        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
                        {
                            times.Add(number);
                        }
                        else if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var real))
                        {
                            times.Add((long)real);
                        }
                    }
                }
                tracks.Add(new TrackView(JsonRead.Str(entry, "taskId") ?? "", times));
            }
        }
        else if (root.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            throw ToolErrors.Upstream("Marvin returned an unexpected response for tracks.");
        }
        return new TracksResult(tracks);
    }

    public async Task<DocResult> GetDocAsync(string id, CancellationToken ct = default)
    {
        var key = id?.Trim() ?? "";
        if (key.Length == 0)
        {
            throw ToolErrors.InvalidValue("id is required.");
        }
        return new DocResult(await api.GetDocAsync(key, ct).ConfigureAwait(false));
    }

    public async Task<CompleteTaskResult> CompleteTaskAsync(string id, int? timeZoneOffsetMinutes, CancellationToken ct = default)
    {
        var taskId = id?.Trim() ?? "";
        if (taskId.Length == 0)
        {
            throw ToolErrors.InvalidValue("id is required.");
        }
        var offset = timeZoneOffsetMinutes ?? config.MarvinTimezoneOffsetMinutes;
        if (offset is < -840 or > 840)
        {
            throw ToolErrors.InvalidValue("timeZoneOffsetMinutes must be between -840 and 840.");
        }
        await api.MarkDoneAsync(taskId, offset, ct).ConfigureAwait(false);
        return new CompleteTaskResult(true, taskId);
    }

    public async Task<BraindumpResult> BraindumpAsync(string text, string? parentId, string? day, string[]? labels, CancellationToken ct = default)
    {
        var titles = SplitTitles(text);
        if (titles.Count > MaxBraindumpLines)
        {
            throw ToolErrors.InvalidValue(
                $"text has {titles.Count} task lines. The limit is {MaxBraindumpLines} tasks per call. Call braindump again for the rest.");
        }

        string? resolvedDay = string.IsNullOrWhiteSpace(day) ? null : ResolveDate(day, "day");
        var resolvedParent = string.IsNullOrWhiteSpace(parentId) ? null : parentId.Trim();
        var labelIds = labels is { Length: > 0 } ? await ResolveLabelIdsAsync(labels, ct).ConfigureAwait(false) : [];

        var created = new List<BraindumpCreated>();
        BraindumpFailure? failed = null;
        IReadOnlyList<string> notAttempted = [];

        for (var i = 0; i < titles.Count; i++)
        {
            var title = titles[i];
            var body = new Dictionary<string, object?>
            {
                ["title"] = title,
                ["timeZoneOffset"] = config.MarvinTimezoneOffsetMinutes,
            };
            if (resolvedDay is not null)
            {
                body["day"] = resolvedDay;
            }
            if (resolvedParent is not null)
            {
                body["parentId"] = resolvedParent;
            }
            if (labelIds.Count > 0)
            {
                body["labelIds"] = labelIds;
            }

            try
            {
                var id = await api.AddTaskAsync(body, ct).ConfigureAwait(false);
                created.Add(new BraindumpCreated(i + 1, title, id));
            }
            catch (ToolException ex)
            {
                failed = new BraindumpFailure(i + 1, title, ex.Code, ex.Detail);
                notAttempted = [.. titles.Skip(i + 1)];
                break;
            }
        }

        return new BraindumpResult(titles.Count, created, failed, notAttempted);
    }

    public ProjectionInput ParseProjection(string? detail, JsonElement? depth)
    {
        bool brief;
        if (detail is null or "brief")
        {
            brief = true;
        }
        else if (detail == "full")
        {
            brief = false;
        }
        else
        {
            throw ToolErrors.InvalidValue("detail must be \"brief\" or \"full\".");
        }

        int? maxDepth = 1;
        if (depth is { } value && value.ValueKind != JsonValueKind.Null)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var levels) && levels >= 1)
            {
                maxDepth = levels;
            }
            else if (value.ValueKind == JsonValueKind.String && value.GetString() == "all")
            {
                maxDepth = null;
            }
            else
            {
                throw ToolErrors.InvalidValue("depth must be 1, an integer greater than 1, or \"all\".");
            }
        }
        return new ProjectionInput(brief, maxDepth);
    }

    public string ResolveDate(string? value, string name = "date", string? defaultValue = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue ?? Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (!DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw ToolErrors.InvalidValue($"{name} must be a date in YYYY-MM-DD format.");
        }
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private async Task<(IReadOnlyList<ItemView> Items, bool Truncated, string? Note)> BuildListAsync(
        IReadOnlyList<JsonElement> roots,
        ProjectionInput projection,
        CancellationToken ct)
    {
        var deep = projection.MaxDepth != 1;
        var needLabels = deep || roots.Any(HasLabels);
        var needSettings = tokens.FullAccessToken is not null && (deep || roots.Any(HasCustomSection));

        var labelNames = needLabels ? await GetLabelNamesAsync(ct).ConfigureAwait(false) : EmptyLabels;
        var settings = needSettings ? await GetSettingsAsync(ct).ConfigureAwait(false) : SettingsSnapshot.Unavailable;

        var ctx = new ProjectionContext
        {
            Full = !projection.Brief,
            MaxDepth = projection.MaxDepth,
            LabelNames = labelNames,
            Settings = settings,
        };

        var tree = await ItemProjector.BuildAsync(
            roots,
            ctx,
            async (parentId, token) => JsonRead.Objects(await api.GetChildrenAsync(parentId, token).ConfigureAwait(false), "children"),
            ct).ConfigureAwait(false);

        var notes = new List<string>();
        if (tree.Truncated)
        {
            notes.Add($"Result cut at {MaxTreeItems} items. Use a smaller depth or a narrower list.");
        }
        if (ctx.NeedsSettingsNote && settings.Note is not null)
        {
            notes.Add(settings.Note);
        }
        return (tree.Items, tree.Truncated, notes.Count == 0 ? null : string.Join(" ", notes));
    }

    private async Task<IReadOnlyDictionary<string, string>> GetLabelNamesAsync(CancellationToken ct)
    {
        var root = await api.GetLabelsAsync(ct).ConfigureAwait(false);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var label in JsonRead.Objects(root, "labels"))
        {
            var id = JsonRead.Str(label, "_id");
            var title = JsonRead.Str(label, "title");
            if (!string.IsNullOrEmpty(id) && title is not null)
            {
                map[id] = title;
            }
        }
        return map;
    }

    private async Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct)
    {
        if (tokens.FullAccessToken is null)
        {
            return SettingsSnapshot.Unavailable;
        }
        return await runtime.Cache.GetOrCreateAsync("settings", config.MarvinCacheTtl, async token =>
        {
            try
            {
                var root = await api.GetSettingAsync("profile.strategySettings.customStructure", token).ConfigureAwait(false);
                return new SettingsSnapshot(true, ParseCustomSections(root), null);
            }
            catch (ToolException)
            {
                return new SettingsSnapshot(
                    false,
                    new Dictionary<string, string>(),
                    "Custom section names could not be read from Marvin settings. Section IDs are shown instead.");
            }
        }, ct).ConfigureAwait(false);
    }

    private async Task<List<string>> ResolveLabelIdsAsync(string[] names, CancellationToken ct)
    {
        var root = await api.GetLabelsAsync(ct).ConfigureAwait(false);
        var labels = JsonRead.Objects(root, "labels")
            .Select(raw => (Id: JsonRead.Str(raw, "_id"), Title: JsonRead.Str(raw, "title")))
            .Where(x => !string.IsNullOrEmpty(x.Id) && !string.IsNullOrEmpty(x.Title))
            .ToList();

        var result = new List<string>();
        foreach (var rawName in names)
        {
            var name = rawName?.Trim() ?? "";
            if (name.Length == 0)
            {
                throw ToolErrors.InvalidValue("labels must not contain empty names.");
            }
            var matches = labels.Where(l => string.Equals(l.Title, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
            {
                var suggestions = Closest(name, labels.Select(l => l.Title!));
                throw ToolErrors.UnknownLabel(name, suggestions);
            }
            if (matches.Count > 1)
            {
                throw ToolErrors.AmbiguousLabel(name, matches.Count);
            }
            var id = matches[0].Id!;
            if (!result.Contains(id))
            {
                result.Add(id);
            }
        }
        return result;
    }

    private static List<string> SplitTitles(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw ToolErrors.InvalidValue("text must contain at least one task title, one per line.");
        }
        var titles = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
        if (titles.Count == 0)
        {
            throw ToolErrors.InvalidValue("text must contain at least one task title, one per line.");
        }
        return titles;
    }

    private static IReadOnlyList<string> Closest(string name, IEnumerable<string> candidates)
    {
        var query = name.ToLowerInvariant();
        return [.. candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(title => (Title: title, Distance: EditDistance(query, title.ToLowerInvariant())))
            .Where(x => x.Distance <= Math.Max(2, x.Title.Length / 3)
                || x.Title.Contains(name, StringComparison.OrdinalIgnoreCase)
                || name.Contains(x.Title, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Distance)
            .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Title)
            .Take(3)];
    }

    private static int EditDistance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    private static IReadOnlyDictionary<string, string> ParseCustomSections(JsonElement? root)
    {
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root is not { ValueKind: JsonValueKind.Object } doc)
        {
            return sections;
        }
        var value = doc.TryGetProperty("val", out var val) ? val : doc;
        CollectSections(value, sections, depth: 0);
        return sections;
    }

    private static void CollectSections(JsonElement node, Dictionary<string, string> sections, int depth)
    {
        if (depth > 3)
        {
            return;
        }
        switch (node.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    CollectSections(item, sections, depth + 1);
                }
                break;
            case JsonValueKind.Object:
                var ownId = JsonRead.Str(node, "_id") ?? JsonRead.Str(node, "id");
                var ownTitle = JsonRead.Str(node, "title") ?? JsonRead.Str(node, "name");
                var isSection = !string.IsNullOrEmpty(ownId) && !string.IsNullOrEmpty(ownTitle);
                if (isSection)
                {
                    sections[ownId!] = ownTitle!;
                }
                foreach (var prop in node.EnumerateObject())
                {
                    switch (prop.Value.ValueKind)
                    {
                        case JsonValueKind.Array:
                            if (prop.Name is "sections" or "items" or "list" or "customSections")
                            {
                                CollectSections(prop.Value, sections, depth + 1);
                            }
                            break;
                        case JsonValueKind.Object:
                            if (!isSection)
                            {
                                var childId = JsonRead.Str(prop.Value, "_id") ?? JsonRead.Str(prop.Value, "id") ?? prop.Name;
                                var childTitle = JsonRead.Str(prop.Value, "title") ?? JsonRead.Str(prop.Value, "name");
                                if (!string.IsNullOrEmpty(childId) && !string.IsNullOrEmpty(childTitle))
                                {
                                    sections[childId] = childTitle;
                                }
                                else
                                {
                                    CollectSections(prop.Value, sections, depth + 1);
                                }
                            }
                            break;
                        case JsonValueKind.String when !isSection && prop.Name is not ("val" or "_id" or "title" or "name" or "id"):
                            sections[prop.Name] = prop.Value.GetString()!;
                            break;
                    }
                }
                break;
        }
    }

    private static bool HasLabels(JsonElement raw) => JsonRead.StringArray(raw, "labelIds").Count > 0;

    private static bool HasCustomSection(JsonElement raw)
    {
        var section = JsonRead.Str(raw, "customSection");
        return !string.IsNullOrWhiteSpace(section) && section != "0";
    }
}
