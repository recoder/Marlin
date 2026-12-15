using System.Text.Json;
using System.Text.Json.Serialization;

namespace MarvinMcp.Marvin;

/// <summary>The stable item shape for list tools.</summary>
public sealed record ItemView
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public bool Done { get; init; }
    public string? ParentId { get; init; }
    public string? Day { get; init; }
    public string Note { get; init; } = "";
    public bool Recurring { get; init; }

    // Metadata fields (section 6.5.1).
    public IReadOnlyList<string>? Labels { get; init; }
    public string? Priority { get; init; }
    public string? Urgency { get; init; }
    public string? MentalWeight { get; init; }
    public string? Dread { get; init; }
    public string? Energy { get; init; }
    public string? Focus { get; init; }
    public bool? Physical { get; init; }
    public string? TaskSize { get; init; }
    public string? DailySection { get; init; }
    public string? BonusSection { get; init; }
    public string? CustomSection { get; init; }
    public string? PlannedWeek { get; init; }
    public string? PlannedMonth { get; init; }
    public string? ReviewDate { get; init; }
    public string? StartDate { get; init; }
    public string? EndDate { get; init; }
    public string? DueDate { get; init; }
    public double? TimeEstimateMinutes { get; init; }
    public bool? Backburner { get; init; }
    public bool? Orbit { get; init; }
    public string? SnoozeUntil { get; init; }
    public string? PermaSnoozeTime { get; init; }

    public IReadOnlyList<ItemView>? Children { get; init; }

    /// <summary>Projection flag. Not part of the JSON shape.</summary>
    [JsonIgnore]
    public bool Brief { get; init; }
}

/// <summary>Writes brief views without unset metadata, and full views with null for unset metadata.</summary>
public sealed class ItemViewJsonConverter : JsonConverter<ItemView>
{
    public override ItemView Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("ItemView is output only.");

    public override void Write(Utf8JsonWriter writer, ItemView value, JsonSerializerOptions options)
    {
        var brief = value.Brief;
        writer.WriteStartObject();

        writer.WriteString("id", value.Id);
        writer.WriteString("kind", value.Kind);
        writer.WriteString("title", value.Title);
        writer.WriteBoolean("done", value.Done);
        WriteNullableString(writer, "parentId", value.ParentId);
        WriteNullableString(writer, "day", value.Day);
        writer.WriteString("note", value.Note);
        writer.WriteBoolean("recurring", value.Recurring);

        WriteLabels(writer, value.Labels, brief);
        WriteMetaString(writer, "priority", value.Priority, brief);
        WriteMetaString(writer, "urgency", value.Urgency, brief);
        WriteMetaString(writer, "mentalWeight", value.MentalWeight, brief);
        WriteMetaString(writer, "dread", value.Dread, brief);
        WriteMetaString(writer, "energy", value.Energy, brief);
        WriteMetaString(writer, "focus", value.Focus, brief);
        WriteMetaBool(writer, "physical", value.Physical, brief);
        WriteMetaString(writer, "taskSize", value.TaskSize, brief);
        WriteMetaString(writer, "dailySection", value.DailySection, brief);
        WriteMetaString(writer, "bonusSection", value.BonusSection, brief);
        WriteMetaString(writer, "customSection", value.CustomSection, brief);
        WriteMetaString(writer, "plannedWeek", value.PlannedWeek, brief);
        WriteMetaString(writer, "plannedMonth", value.PlannedMonth, brief);
        WriteMetaString(writer, "reviewDate", value.ReviewDate, brief);
        WriteMetaString(writer, "startDate", value.StartDate, brief);
        WriteMetaString(writer, "endDate", value.EndDate, brief);
        WriteMetaString(writer, "dueDate", value.DueDate, brief);
        WriteMetaNumber(writer, "timeEstimateMinutes", value.TimeEstimateMinutes, brief);
        WriteMetaBool(writer, "backburner", value.Backburner, brief);
        WriteMetaBool(writer, "orbit", value.Orbit, brief);
        WriteMetaString(writer, "snoozeUntil", value.SnoozeUntil, brief);
        WriteMetaString(writer, "permaSnoozeTime", value.PermaSnoozeTime, brief);

        if (value.Children is { Count: > 0 })
        {
            writer.WritePropertyName("children");
            writer.WriteStartArray();
            foreach (var child in value.Children)
            {
                Write(writer, child, options);
            }
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteLabels(Utf8JsonWriter writer, IReadOnlyList<string>? labels, bool brief)
    {
        if (brief && labels is not { Count: > 0 })
        {
            return;
        }
        writer.WritePropertyName("labels");
        writer.WriteStartArray();
        foreach (var label in labels ?? [])
        {
            writer.WriteStringValue(label);
        }
        writer.WriteEndArray();
    }

    private static void WriteMetaString(Utf8JsonWriter writer, string name, string? value, bool brief)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
        else if (!brief)
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteMetaNumber(Utf8JsonWriter writer, string name, double? value, bool brief)
    {
        if (value is not null)
        {
            writer.WriteNumber(name, value.Value);
        }
        else if (!brief)
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteMetaBool(Utf8JsonWriter writer, string name, bool? value, bool brief)
    {
        if (value is true)
        {
            writer.WriteBoolean(name, true);
        }
        else if (!brief)
        {
            writer.WriteBoolean(name, value ?? false);
        }
    }
}
