namespace TriageHub.Modules.Trial.Internal;

/// <summary>A trial site (one government medical college ED); public facts only.</summary>
internal sealed class Site
{
    public Guid Id { get; init; }

    public required string Code { get; init; }

    public required string Name { get; init; }

    public string? District { get; init; }

    public bool IsLead { get; init; }

    public int? Beds { get; init; }

    public int? OpVolume2023 { get; init; }

    public required string Timezone { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
