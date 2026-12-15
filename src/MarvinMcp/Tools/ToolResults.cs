using System.Text.Json;
using System.Text.Json.Serialization;
using MarvinMcp.Marvin;
using ModelContextProtocol.Protocol;

namespace MarvinMcp.Tools;

public static class ToolJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new ItemViewJsonConverter());
        return options;
    }
}

public static class ToolResult
{
    // MCP clients such as Claude pass only the text block to the model, not
    // structuredContent. Put the full JSON in the text block too.
    public static CallToolResult Ok<T>(T value, string summary)
    {
        var structured = JsonSerializer.SerializeToElement(value, ToolJson.Options);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = $"{summary}\n{structured.GetRawText()}" }],
            StructuredContent = structured,
        };
    }
}

public sealed record TestConnectionResult(bool Ok, bool LimitedTokenValid, bool FullTokenConfigured);

public sealed record DateItemsResult(string Date, IReadOnlyList<ItemView> Items, bool Truncated, string? Note);

public sealed record DueItemsResult(string By, IReadOnlyList<ItemView> Items, bool Truncated, string? Note);

public sealed record ChildrenResult(string ParentId, IReadOnlyList<ItemView> Items, bool Truncated, string? Note);

public sealed record ReferenceListResult<T>(IReadOnlyList<T> Items);

public sealed record CategoryView(string Id, string Title, string? ParentId, string Kind, string? Color, string? Icon);

public sealed record LabelView(string Id, string Title, string? GroupId, string? Color, string? Icon);

public sealed record GoalView(string Id, string Title, string? Status, string? ParentId, string? DueDate, int? Importance, int? Difficulty);

public sealed record TimeBlockView(string Id, string Title, string? StartTime, int? DurationMinutes, bool IsSection, string? Note);

public sealed record TimeBlocksResult(string Date, IReadOnlyList<TimeBlockView> Items);

public sealed record TrackedItemView(string Id, string Db, string Title);

public sealed record TrackedItemResult(TrackedItemView? Item);

public sealed record TrackView(string TaskId, IReadOnlyList<long> Times);

public sealed record TracksResult(IReadOnlyList<TrackView> Tracks);

public sealed record DocResult(JsonElement Doc);

public sealed record CompleteTaskResult(bool Ok, string Id);

public sealed record BraindumpCreated(int Index, string Title, string? Id);

public sealed record BraindumpFailure(int Index, string Title, string Code, string Message);

public sealed record BraindumpResult(
    int Requested,
    IReadOnlyList<BraindumpCreated> Created,
    BraindumpFailure? Failed,
    IReadOnlyList<string> NotAttempted);
