using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MarvinMcp.Tools;

[McpServerToolType]
public sealed class ReadTools(ToolRuntime runtime)
{
    internal const string ProjectionHelp =
        "detail: \"brief\" (default) shows only set metadata; \"full\" shows all metadata with null for unset values. " +
        "depth: 1 (default) shows only the first level; an integer greater than 1 or \"all\" adds child items of projects. " +
        "Results are cut at 200 items.";

    [McpServerTool(Name = "test_connection", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(TestConnectionResult))]
    [Description("Check the Marvin API token on this connection. Returns ok, limitedTokenValid, and fullTokenConfigured. Costs one Marvin request.")]
    public async Task<CallToolResult> TestConnection(CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().TestConnectionAsync(ct);
        var text = result.Ok
            ? "Marvin accepted the API token."
            : "Marvin did not accept the API token. Log in again with a valid token.";
        return ToolResult.Ok(result, text);
    }

    [McpServerTool(Name = "get_today", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(DateItemsResult))]
    [Description("Get the tasks and projects scheduled for a day in Marvin Today (default today). Use this for a daily plan. " + ProjectionHelp)]
    public async Task<CallToolResult> GetToday(
        [Description("Day to read in YYYY-MM-DD format. Default: today in the configured local timezone.")] string? date = null,
        [Description("Projection detail: \"brief\" (default) or \"full\".")] string? detail = null,
        [Description("Tree depth: 1 (default), an integer greater than 1, or \"all\".")] JsonElement? depth = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetTodayAsync(date, detail, depth, ct);
        return ToolResult.Ok(result, ItemsText("Today", result.Date, result.Items, result.Truncated));
    }

    [McpServerTool(Name = "get_due", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(DueItemsResult))]
    [Description("Get open tasks and projects due today or earlier. Use this to find deadlines and overdue work. " + ProjectionHelp)]
    public async Task<CallToolResult> GetDue(
        [Description("Read items due on or before this day in YYYY-MM-DD format. Default: today in the configured local timezone.")] string? by = null,
        [Description("Projection detail: \"brief\" (default) or \"full\".")] string? detail = null,
        [Description("Tree depth: 1 (default), an integer greater than 1, or \"all\".")] JsonElement? depth = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetDueAsync(by, detail, depth, ct);
        return ToolResult.Ok(result, ItemsText("Due", result.By, result.Items, result.Truncated));
    }

    [McpServerTool(Name = "get_completed", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(DateItemsResult))]
    [Description("Get completed tasks for a day (default today), grouped by the task day. " + ProjectionHelp)]
    public async Task<CallToolResult> GetCompleted(
        [Description("Day to read in YYYY-MM-DD format. Default: today in the configured local timezone.")] string? date = null,
        [Description("Projection detail: \"brief\" (default) or \"full\".")] string? detail = null,
        [Description("Tree depth: 1 (default), an integer greater than 1, or \"all\".")] JsonElement? depth = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetCompletedAsync(date, detail, depth, ct);
        return ToolResult.Ok(result, ItemsText("Completed", result.Date, result.Items, result.Truncated));
    }

    [McpServerTool(Name = "get_children", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(ChildrenResult))]
    [Description("Get open child tasks and projects of a project or category (experimental endpoint). Use parentId \"unassigned\" for Inbox items. " + ProjectionHelp)]
    public async Task<CallToolResult> GetChildren(
        [Description("Parent project or category ID. Use \"unassigned\" for the Inbox.")] string parentId,
        [Description("Projection detail: \"brief\" (default) or \"full\".")] string? detail = null,
        [Description("Tree depth: 1 (default), an integer greater than 1, or \"all\".")] JsonElement? depth = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetChildrenAsync(parentId, detail, depth, ct);
        var text = ItemsText("Children", result.ParentId, result.Items, result.Truncated);
        return ToolResult.Ok(result, text);
    }

    [McpServerTool(Name = "list_categories", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(ReferenceListResult<CategoryView>))]
    [Description("List categories and projects with their IDs, parents, kind, color, and icon. Cached for a short time.")]
    public async Task<CallToolResult> ListCategories(CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().ListCategoriesAsync(ct);
        return ToolResult.Ok(result, $"Found {result.Items.Count} categories and projects.");
    }

    [McpServerTool(Name = "list_labels", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(ReferenceListResult<LabelView>))]
    [Description("List labels with their IDs, titles, groups, color, and icon. Use the names with braindump. Cached for a short time.")]
    public async Task<CallToolResult> ListLabels(CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().ListLabelsAsync(ct);
        return ToolResult.Ok(result, $"Found {result.Items.Count} labels.");
    }

    [McpServerTool(Name = "list_goals", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(ReferenceListResult<GoalView>))]
    [Description("List goals with their status, parent, due date, importance, and difficulty. Cached for a short time.")]
    public async Task<CallToolResult> ListGoals(CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().ListGoalsAsync(ct);
        return ToolResult.Ok(result, $"Found {result.Items.Count} goals.");
    }

    [McpServerTool(Name = "list_time_blocks", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(TimeBlocksResult))]
    [Description("List time blocks for a day (default today). Uses an experimental Marvin endpoint. Times are HH:mm; duration is in minutes.")]
    public async Task<CallToolResult> ListTimeBlocks(
        [Description("Day to read in YYYY-MM-DD format. Default: today in the configured local timezone.")] string? date = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().ListTimeBlocksAsync(date, ct);
        return ToolResult.Ok(result, $"Time blocks ({result.Date}): {result.Items.Count}.");
    }

    [McpServerTool(Name = "get_tracked_item", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(TrackedItemResult))]
    [Description("Get the task whose time is tracked now. Returns item: null when no timer is running.")]
    public async Task<CallToolResult> GetTrackedItem(CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetTrackedItemAsync(ct);
        var text = result.Item is { } item
            ? $"Tracking task '{item.Title}' ({item.Id})."
            : "No task is being tracked.";
        return ToolResult.Ok(result, text);
    }

    [McpServerTool(Name = "get_track_info", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(TracksResult))]
    [Description("Get time tracks (epoch milliseconds) for up to 100 task IDs, or for a date. Give taskIds or date, not both.")]
    public async Task<CallToolResult> GetTrackInfo(
        [Description("Task IDs to read tracks for. At most 100 IDs.")] string[]? taskIds = null,
        [Description("Day to read tracks for in YYYY-MM-DD format.")] string? date = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetTrackInfoAsync(taskIds, date, ct);
        return ToolResult.Ok(result, $"Found {result.Tracks.Count} time tracks.");
    }

    [McpServerTool(Name = "get_doc", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(DocResult))]
    [Description("Read one raw Marvin document by ID (experimental, needs a full access token). Returns documents as-is, including settings documents. Use only when the other tools do not give the field you need.")]
    public async Task<CallToolResult> GetDoc(
        [Description("Marvin document ID, for example a task ID or a settings key such as profile.strategySettings.labelSettings.groups.")] string id,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().GetDocAsync(id, ct);
        return ToolResult.Ok(result, $"Document '{id}' loaded.");
    }

    private static string ItemsText(string label, string scope, IReadOnlyList<Marvin.ItemView> items, bool truncated) =>
        $"{label} ({scope}): {items.Count} item{(items.Count == 1 ? "" : "s")}{(truncated ? "; result cut at 200 items" : "")}.";
}
