namespace MarvinMcp.Marvin;

/// <summary>Maps stored Marvin numbers and strings to the names the app shows.</summary>
public static class MetadataMap
{
    private static readonly Dictionary<int, string> UrgencyNames = new()
    {
        [1] = "somewhat urgent",
        [2] = "urgent",
        [3] = "very urgent",
        [4] = "extremely urgent",
    };

    private static readonly Dictionary<int, string> WeightNames = new()
    {
        [1] = "on my mind",
        [2] = "weighing on me",
        [3] = "heavy weight",
        [4] = "overwhelming",
    };

    private static readonly Dictionary<int, string> DreadNames = new()
    {
        [1] = "a little",
        [2] = "dread",
        [3] = "a lot",
        [4] = "toxic",
    };

    private static readonly Dictionary<int, string> SizeNames = new()
    {
        [1] = "XS",
        [2] = "S",
        [3] = "M",
        [4] = "L",
        [5] = "XL",
    };

    private static readonly Dictionary<int, string> EnergyNames = new()
    {
        [1] = "low",
        [2] = "high",
    };

    public static string? Urgency(int? value) => Lookup(UrgencyNames, value);

    public static string? MentalWeight(int? value) => Lookup(WeightNames, value);

    public static string? Dread(int? value) => Lookup(DreadNames, value);

    public static string? TaskSize(int? value) => Lookup(SizeNames, value);

    public static string? Energy(int? value) => Lookup(EnergyNames, value);

    public static string? Focus(int? value) => Lookup(EnergyNames, value);

    /// <summary>Tasks use isStarred: 3 = P1, 2 = P2, 1 = P3, -1 = low.</summary>
    public static string? TaskPriority(int? isStarred) => isStarred switch
    {
        3 => "p1",
        2 => "p2",
        1 => "p3",
        -1 => "low",
        _ => null,
    };

    /// <summary>Projects store priority as high, mid, or low (= P1, P2, P3).</summary>
    public static string? ProjectPriority(string? priority) => priority?.Trim().ToLowerInvariant() switch
    {
        "high" => "p1",
        "mid" => "p2",
        "low" => "p3",
        _ => null,
    };

    private static string? Lookup(Dictionary<int, string> names, int? value) =>
        value is { } v && names.TryGetValue(v, out var name) ? name : null;
}
