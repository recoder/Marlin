using System.ComponentModel;
using System.Net;
using System.Reflection;
using MarvinMcp.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MarvinMcp.Tests;

public sealed class ToolMetadataTests
{
    private sealed record ToolInfo(MethodInfo Method, McpServerToolAttribute Attribute, string Description);

    private static ToolInfo[] ToolMethods(Type type) =>
        [.. type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => new ToolInfo(
                method,
                method.GetCustomAttribute<McpServerToolAttribute>()!,
                method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? ""))
            .Where(x => x.Attribute is not null)];

    [Fact]
    public void Tools_HaveExpectedNamesAndAnnotations()
    {
        var read = ToolMethods(typeof(ReadTools));
        var write = ToolMethods(typeof(WriteTools));

        var expectedRead = new[]
        {
            "test_connection", "get_today", "get_due", "get_completed", "get_children",
            "list_categories", "list_labels", "list_goals", "list_time_blocks",
            "get_tracked_item", "get_track_info", "get_doc",
        };
        Assert.Equal(expectedRead.Order(), read.Select(x => x.Attribute.Name!).Order());
        Assert.Equal(new[] { "braindump", "complete_task" }.Order(), write.Select(x => x.Attribute.Name!).Order());

        foreach (var tool in read)
        {
            Assert.True(tool.Attribute.ReadOnly, tool.Attribute.Name);
            Assert.False(tool.Attribute.Destructive, tool.Attribute.Name);
            Assert.True(tool.Attribute.UseStructuredContent, tool.Attribute.Name);
            Assert.NotNull(tool.Attribute.OutputSchemaType);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), tool.Attribute.Name);
        }
        foreach (var tool in write)
        {
            Assert.False(tool.Attribute.ReadOnly, tool.Attribute.Name);
            Assert.False(tool.Attribute.Destructive, tool.Attribute.Name);
            Assert.False(tool.Attribute.Idempotent, tool.Attribute.Name);
            Assert.True(tool.Attribute.UseStructuredContent, tool.Attribute.Name);
            Assert.NotNull(tool.Attribute.OutputSchemaType);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), tool.Attribute.Name);
        }
    }

    [Fact]
    public void ToolDescriptions_MentionDepthAndDetailLimits()
    {
        foreach (var tool in ToolMethods(typeof(ReadTools)).Where(x => x.Attribute.Name is "get_today" or "get_due" or "get_completed" or "get_children"))
        {
            Assert.Contains("brief", tool.Description);
            Assert.Contains("full", tool.Description);
            Assert.Contains("depth", tool.Description);
            Assert.Contains("200", tool.Description);
        }
        var braindump = ToolMethods(typeof(WriteTools)).Single(x => x.Attribute.Name == "braindump");
        Assert.Contains("Max 10", braindump.Description);
        Assert.Contains("never retries", braindump.Description);
    }

    [Fact]
    public async Task ToolWrappers_ReturnSummaryWithFullJsonInTextAndStructuredContent()
    {
        var kit = ToolKit.Create((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/todayItems" => Http.Json("""[{"_id":"t1","db":"Tasks","title":"Task"}]"""),
            "/api/test" => Http.Text("OK"),
            "/api/markDone" => Http.Empty(HttpStatusCode.OK),
            "/api/addTask" => Http.Json("""{"_id":"n1"}"""),
            _ => Http.Json("[]"),
        });

        var read = new ReadTools(kit.Runtime);
        var test = await read.TestConnection();
        Assert.Equal("Marvin accepted the API token.", Summary(test));
        Assert.True(test.StructuredContent!.Value.GetProperty("ok").GetBoolean());
        Assert.Equal(test.StructuredContent.Value.GetRawText(), JsonFromText(test).GetRawText());

        var today = await read.GetToday("2026-12-15");
        Assert.Equal("Today (2026-12-15): 1 item.", Summary(today));
        var structured = today.StructuredContent!.Value;
        Assert.Equal("2026-12-15", structured.GetProperty("date").GetString());
        Assert.Equal("t1", structured.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.False(structured.GetProperty("truncated").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, structured.GetProperty("note").ValueKind);
        var textJson = JsonFromText(today);
        Assert.Equal("Task", textJson.GetProperty("items")[0].GetProperty("title").GetString());
        Assert.Equal(structured.GetRawText(), textJson.GetRawText());

        var write = new WriteTools(kit.Runtime);
        var complete = await write.CompleteTask("t1");
        Assert.Equal("Marked task t1 as done.", Summary(complete));
        Assert.Equal("t1", complete.StructuredContent!.Value.GetProperty("id").GetString());
        Assert.Equal("t1", JsonFromText(complete).GetProperty("id").GetString());

        var dump = await write.Braindump("One\nTwo");
        Assert.Equal("Created 2 tasks.", Summary(dump));
        Assert.Equal(2, dump.StructuredContent!.Value.GetProperty("requested").GetInt32());
        Assert.Equal(2, JsonFromText(dump).GetProperty("requested").GetInt32());
    }

    private static string Text(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().Single().Text;

    private static string Summary(CallToolResult result) => Text(result).Split('\n', 2)[0];

    private static System.Text.Json.JsonElement JsonFromText(CallToolResult result)
    {
        var text = Text(result);
        var newline = text.IndexOf('\n');
        Assert.True(newline > 0, "text block must have a summary line and JSON");
        using var document = System.Text.Json.JsonDocument.Parse(text[(newline + 1)..]);
        var json = document.RootElement.Clone();
        Assert.Equal(System.Text.Json.JsonValueKind.Object, json.ValueKind);
        return json;
    }
}
