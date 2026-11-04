namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Care areas (ADR 0020 §2): the physical parts of the ED where a zone's patients are cared for. A device's setting picks
/// what its lists open filtered to; nobody is locked to an area. Fail safe: a device with no setting shows everything, and
/// an arrival with no known zone (not triaged yet) is in every filter, as on the board (ADR 0018).
/// </summary>
public static class CareAreas
{
    public const string All = "all";

    public static readonly string[] Areas = ["triage_desk", "red", "yellow", "green"];

    /// <summary>A tablet holds one area; a workstation or laptop one or more, or <c>all</c>; other kinds hold none.</summary>
    public static bool ValidFor(string kind, string[]? areas) => kind switch
    {
        "tablet" => areas is [var one] && Areas.Contains(one),
        "workstation" or "laptop" => areas is [All] || (areas is { Length: > 0 } && areas.All(Areas.Contains) && areas.Distinct().Count() == areas.Length),
        _ => false,
    };

    /// <summary>What a device shows: its setting, or everything when none is set.</summary>
    public static string[] Effective(string[]? setting) => setting is { Length: > 0 } ? setting : [All];

    /// <summary>A filter as sent (<c>red,yellow</c> or <c>all</c>); null when a value is not an area.</summary>
    public static string[]? Parse(string filter)
    {
        var areas = filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return areas.Length > 0 && areas.All(a => a == All || Areas.Contains(a)) ? areas : null;
    }

    /// <summary>The area an arrival is cared for in, from its zone; null (in every filter) before triage or for a zone not known here.</summary>
    public static string? OfZone(string? zone) => zone is "red" or "yellow" or "green" ? zone : null;

    public static bool Shows(IReadOnlyCollection<string> filter, string? area) => area is null || filter.Contains(All) || filter.Contains(area);
}
