using System.Globalization;
using System.Text.Json;

namespace MarvinMcp.Marvin;

public sealed record SettingsSnapshot(bool Available, IReadOnlyDictionary<string, string> CustomSections, string? Note)
{
    public static SettingsSnapshot Unavailable { get; } = new(
        false,
        new Dictionary<string, string>(),
        "Custom section names need a full access token. Section IDs are shown instead.");
}

public sealed class ProjectionContext
{
    public required bool Full { get; init; }

    /// <summary>1 = top-level items only. null = all levels.</summary>
    public required int? MaxDepth { get; init; }

    public required IReadOnlyDictionary<string, string> LabelNames { get; init; }
    public required SettingsSnapshot Settings { get; init; }

    public bool NeedsSettingsNote { get; set; }
}

public sealed record TreeResult(IReadOnlyList<ItemView> Items, bool Truncated);

public static class ItemProjector
{
    public const int MaxItems = 200;

    public static ItemView Project(JsonElement raw, ProjectionContext ctx)
    {
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw ToolErrors.Upstream("Marvin returned an item that is not an object.");
        }

        var id = JsonRead.Str(raw, "_id");
        if (string.IsNullOrEmpty(id))
        {
            throw ToolErrors.Upstream("Marvin returned an item without an id.");
        }

        var db = JsonRead.Str(raw, "db");
        var type = JsonRead.Str(raw, "type");
        var isProject = db == "Categories" && type != "category";

        IReadOnlyList<string> labels = [];
        var rawLabelIds = JsonRead.StringArray(raw, "labelIds");
        if (rawLabelIds.Count > 0)
        {
            var names = new List<string>();
            foreach (var labelId in rawLabelIds)
            {
                if (ctx.LabelNames.TryGetValue(labelId, out var name) && !names.Contains(name))
                {
                    names.Add(name);
                }
            }
            labels = names;
        }

        string? customSection = null;
        var rawSection = JsonRead.Str(raw, "customSection");
        if (!string.IsNullOrWhiteSpace(rawSection) && rawSection != "0")
        {
            if (ctx.Settings.Available && ctx.Settings.CustomSections.TryGetValue(rawSection, out var sectionName))
            {
                customSection = sectionName;
            }
            else
            {
                customSection = rawSection;
                if (!ctx.Settings.Available)
                {
                    ctx.NeedsSettingsNote = true;
                }
            }
        }

        var estimateMs = JsonRead.Num(raw, "timeEstimate");
        double? estimateMinutes = estimateMs is > 0 ? Math.Round(estimateMs.Value / 60_000, 2) : null;

        var snoozeMs = JsonRead.Num(raw, "itemSnoozeTime");
        string? snoozeUntil = null;
        if (snoozeMs is > 0)
        {
            try
            {
                snoozeUntil = DateTimeOffset.FromUnixTimeMilliseconds((long)snoozeMs.Value)
                    .UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            }
            catch (ArgumentOutOfRangeException)
            {
                snoozeUntil = null;
            }
        }

        var priority = isProject
            ? MetadataMap.ProjectPriority(JsonRead.Str(raw, "priority"))
            : MetadataMap.TaskPriority(JsonRead.Int(raw, "isStarred"));

        return new ItemView
        {
            Id = id,
            Kind = isProject ? "project" : "task",
            Title = JsonRead.Str(raw, "title") ?? "",
            Done = JsonRead.Bool(raw, "done"),
            ParentId = JsonRead.Ref(JsonRead.Str(raw, "parentId")),
            Day = JsonRead.Day(JsonRead.Str(raw, "day")),
            Note = JsonRead.Str(raw, "note") ?? "",
            Recurring = JsonRead.Bool(raw, "recurring"),
            Brief = !ctx.Full,
            Labels = labels.Count > 0 ? labels : null,
            Priority = priority,
            Urgency = MetadataMap.Urgency(JsonRead.Int(raw, "isUrgent")),
            MentalWeight = MetadataMap.MentalWeight(JsonRead.Int(raw, "mentalWeight")),
            Dread = MetadataMap.Dread(JsonRead.Int(raw, "isFrogged")),
            Energy = MetadataMap.Energy(JsonRead.Int(raw, "energyAmount")),
            Focus = MetadataMap.Focus(JsonRead.Int(raw, "focusLevel")),
            Physical = JsonRead.Bool(raw, "isPhysical") ? true : null,
            TaskSize = MetadataMap.TaskSize(JsonRead.Int(raw, "taskSize")),
            DailySection = CleanSection(JsonRead.Str(raw, "dailySection"), ["Morning", "Afternoon", "Evening"]),
            BonusSection = CleanSection(JsonRead.Str(raw, "bonusSection"), ["Essential", "Bonus"]),
            CustomSection = customSection,
            PlannedWeek = JsonRead.Day(JsonRead.Str(raw, "plannedWeek")),
            PlannedMonth = JsonRead.Day(JsonRead.Str(raw, "plannedMonth")),
            ReviewDate = JsonRead.Day(JsonRead.Str(raw, "reviewDate")),
            StartDate = JsonRead.Day(JsonRead.Str(raw, "startDate")),
            EndDate = JsonRead.Day(JsonRead.Str(raw, "endDate")),
            DueDate = JsonRead.Day(JsonRead.Str(raw, "dueDate")),
            TimeEstimateMinutes = estimateMinutes,
            Backburner = JsonRead.Bool(raw, "backburner") ? true : null,
            Orbit = JsonRead.Bool(raw, "orbit") ? true : null,
            SnoozeUntil = snoozeUntil,
            PermaSnoozeTime = CleanTime(JsonRead.Str(raw, "permaSnoozeTime")),
        };
    }

    public static async Task<TreeResult> BuildAsync(
        IReadOnlyList<JsonElement> roots,
        ProjectionContext ctx,
        Func<string, CancellationToken, Task<IReadOnlyList<JsonElement>>> loadChildren,
        CancellationToken ct)
    {
        var items = new List<ItemView>();
        var count = 0;
        var truncated = false;

        async Task<ItemView> BuildNodeAsync(JsonElement raw, int level)
        {
            var view = Project(raw, ctx);
            count++;

            if (view.Kind != "project" || (ctx.MaxDepth is { } maxDepth && level >= maxDepth))
            {
                return view;
            }
            if (count >= MaxItems)
            {
                truncated = true;
                return view;
            }

            var childRaws = await loadChildren(view.Id, ct).ConfigureAwait(false);
            if (childRaws.Count == 0)
            {
                return view;
            }

            var children = new List<ItemView>();
            foreach (var childRaw in childRaws)
            {
                if (count >= MaxItems)
                {
                    truncated = true;
                    break;
                }
                children.Add(await BuildNodeAsync(childRaw, level + 1).ConfigureAwait(false));
            }
            return children.Count > 0 ? view with { Children = children } : view;
        }

        foreach (var root in roots)
        {
            if (count >= MaxItems)
            {
                truncated = true;
                break;
            }
            items.Add(await BuildNodeAsync(root, 1).ConfigureAwait(false));
        }

        return new TreeResult(items, truncated);
    }

    private static string? CleanSection(string? value, string[] allowed) =>
        value is not null && allowed.Contains(value.Trim(), StringComparer.Ordinal) ? value.Trim() : null;

    private static string? CleanTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "0")
        {
            return null;
        }
        var text = value.Trim();
        return TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? text : null;
    }
}
