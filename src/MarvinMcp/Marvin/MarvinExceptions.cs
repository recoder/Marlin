using ModelContextProtocol;

namespace MarvinMcp.Marvin;

/// <summary>A tool failure. The MCP SDK returns this as an error tool result with the message text.</summary>
public class ToolException(string code, string message) : McpException($"{code}: {message}")
{
    public string Code { get; } = code;
    public string Detail { get; } = message;
}

public static class ToolErrors
{
    public static ToolException FullAccessRequired() =>
        new("full_access_required", "This tool needs a full access token. Log in again and add the full access token.");

    public static ToolException InvalidValue(string message) => new("invalid_value", message);

    public static ToolException NotFound(string message) => new("not_found", message);

    public static ToolException UnknownLabel(string name, IReadOnlyList<string> suggestions)
    {
        var hint = suggestions.Count == 0
            ? "Use list_labels to see the label names."
            : $"Closest names: {string.Join(", ", suggestions)}.";
        return new("unknown_label", $"No label is named '{name}'. {hint} The server never creates a label.");
    }

    public static ToolException AmbiguousLabel(string name, int count) =>
        new("ambiguous_label", $"{count} labels are named '{name}'. Rename the labels in Marvin so the name is unique.");

    public static ToolException UpstreamUnreachable(string endpoint, bool mayHaveWritten)
    {
        var tail = mayHaveWritten
            ? "The write may or may not have happened. Check before you retry."
            : "Check your network and try again.";
        return new("upstream_unreachable", $"Could not reach Marvin ({endpoint}). {tail}");
    }

    public static ToolException Upstream(string message) => new("upstream_error", message);
}
