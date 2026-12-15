using System.Globalization;
using System.Text.Json;

namespace MarvinMcp.Marvin;

/// <summary>Tolerant readers for Marvin documents. Marvin uses several forms for "no value".</summary>
internal static class JsonRead
{
    public static string? Str(JsonElement doc, string name) =>
        doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static bool Bool(JsonElement doc, string name) =>
        doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static int? Int(JsonElement doc, string name)
    {
        if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.Number when value.TryGetDouble(out var real) && real is >= int.MinValue and <= int.MaxValue => (int)real,
            JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    public static double? Num(JsonElement doc, string name)
    {
        if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    public static IReadOnlyList<string> StringArray(JsonElement doc, string name)
    {
        if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return [.. value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length > 0)];
    }

    /// <summary>Null for no value and for Marvin's reference sentinels.</summary>
    public static string? Ref(string? value) =>
        string.IsNullOrWhiteSpace(value) || value is "unassigned" or "root" ? null : value;

    public static string? Day(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "unassigned" ? null : value;

    /// <summary>Returns the object items of an array response; empty when Marvin answers null or nothing.</summary>
    public static IReadOnlyList<JsonElement> Objects(JsonElement root, string endpoint)
    {
        if (root.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return [];
        }
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw ToolErrors.Upstream($"Marvin returned an unexpected response for {endpoint}.");
        }
        return [.. root.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)];
    }
}
