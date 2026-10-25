using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TriageHub.BuildingBlocks.Auditing;

/// <summary>
/// Marks a column as identifying ([PII] in the data model). The audit log stores a placeholder instead of its value:
/// the row is referenced by entity and id, never copied (ADR 0011).
/// </summary>
public static class IdentifyingProperty
{
    public const string Placeholder = "[identifying]";

    private const string Annotation = "TriageHub:Identifying";

    public static PropertyBuilder<T> IsIdentifying<T>(this PropertyBuilder<T> property) => property.HasAnnotation(Annotation, true);

    internal static bool IsIdentifying(this IReadOnlyProperty property) => property.FindAnnotation(Annotation)?.Value is true;
}
