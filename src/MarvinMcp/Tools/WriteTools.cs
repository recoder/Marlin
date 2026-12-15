using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MarvinMcp.Tools;

[McpServerToolType]
public sealed class WriteTools(ToolRuntime runtime)
{
    [McpServerTool(Name = "complete_task", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(CompleteTaskResult))]
    [Description("Mark a task done with Marvin's markDone endpoint (experimental). Works on tasks only; projects are rejected. Marvin stops time tracking and handles recurring tasks. Confirm the result in the Marvin app.")]
    public async Task<CallToolResult> CompleteTask(
        [Description("ID of the task to mark done.")] string id,
        [Description("Timezone offset in minutes from UTC. Default: the configured server offset.")] int? timeZoneOffsetMinutes = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().CompleteTaskAsync(id, timeZoneOffsetMinutes, ct);
        return ToolResult.Ok(result, $"Marked task {result.Id} as done.");
    }

    [McpServerTool(Name = "braindump", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(BraindumpResult))]
    [Description("Capture many tasks quickly. Put one task title per line in text; blank lines are ignored. Max 10 task lines per call. Titles are saved exactly as written (shortcuts such as #project or @label are off). Optional parentId, day (YYYY-MM-DD), and label names apply to all tasks. Labels must already exist; an unknown name fails before any task is created. Marvin allows about one new task every 3 seconds, so 10 tasks take about 30 seconds. If a task fails, the call stops and reports what was created and what was not attempted. The server never retries a create automatically.")]
    public async Task<CallToolResult> Braindump(
        [Description("One task title per line. Max 10 non-empty lines.")] string text,
        [Description("Optional project or category ID for all tasks. Omit for the Inbox.")] string? parentId = null,
        [Description("Optional day for all tasks in YYYY-MM-DD format. Omit for unscheduled tasks.")] string? day = null,
        [Description("Optional label names for all tasks. Each name must match an existing Marvin label.")] string[]? labels = null,
        CancellationToken ct = default)
    {
        var result = await runtime.ForCurrentRequest().BraindumpAsync(text, parentId, day, labels, ct);
        var text2 = result.Failed is { } failed
            ? $"Created {result.Created.Count} of {result.Requested} tasks. Task {failed.Index} failed: {failed.Code}. {result.NotAttempted.Count} not attempted."
            : $"Created {result.Created.Count} task{(result.Created.Count == 1 ? "" : "s")}.";
        return ToolResult.Ok(result, text2);
    }
}
