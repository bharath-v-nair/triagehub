using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.BuildingBlocks.Auditing;

/// <summary>
/// Writes one audit row for every row a module context inserts, updates or deletes, in the same transaction as the
/// change (ADR 0011, N32). Inserts record the new row, deletes the old row, updates only the changed columns before and
/// after; identifying columns are replaced by <see cref="IdentifyingProperty.Placeholder"/>. Old values are read before
/// the save, new ones after it, so database-generated values are included.
/// </summary>
internal sealed class AuditInterceptor(AuditWriter writer) : SaveChangesInterceptor
{
    private List<Pending>? _pending;

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
        throw new InvalidOperationException("Use SaveChangesAsync: audit rows are written with the change.");

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        _pending = [.. eventData.Context!.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(Capture)];
        return ValueTask.FromResult(result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        var pending = _pending ?? [];
        _pending = null;
        await writer.WriteAsync([.. pending.Select(Complete)], cancellationToken);
        return result;
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _pending = null;
        return Task.CompletedTask;
    }

    private static Pending Capture(EntityEntry entry) => entry.State switch
    {
        EntityState.Added => new Pending(entry, "insert", [.. entry.Metadata.GetProperties()], Before: null),
        EntityState.Modified => Changed(entry, [.. entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata)]),
        _ => new Pending(entry, "delete", [], Values(entry, entry.Metadata.GetProperties(), original: true)),
    };

    private static Pending Changed(EntityEntry entry, IProperty[] changed) => new(entry, "update", changed, Values(entry, changed, original: true));

    private static AuditEntry Complete(Pending pending)
    {
        var entry = pending.Entry;
        var key = string.Join(",", entry.Metadata.FindPrimaryKey()!.Properties.Select(p => entry.Property(p.Name).CurrentValue));
        var siteId = entry.Metadata.FindProperty(ModuleDbContext.SiteIdProperty) is null ? null : entry.Property(ModuleDbContext.SiteIdProperty).CurrentValue as Guid?;
        var after = pending.Action == "delete" ? null : Values(entry, pending.Recorded, original: false);
        return new AuditEntry(pending.Action, $"{entry.Metadata.GetSchema()}.{entry.Metadata.GetTableName()}", key, siteId, pending.Before, after);
    }

    private static JsonObject Values(EntityEntry entry, IEnumerable<IProperty> properties, bool original)
    {
        var values = new JsonObject();
        foreach (var property in properties)
        {
            var value = original ? entry.Property(property.Name).OriginalValue : entry.Property(property.Name).CurrentValue;
            values[property.GetColumnName()] = property.IsIdentifying() ? IdentifyingProperty.Placeholder : JsonSerializer.SerializeToNode(value);
        }

        return values;
    }

    /// <param name="Recorded">The columns whose new values are recorded after the save.</param>
    private sealed record Pending(EntityEntry Entry, string Action, IProperty[] Recorded, JsonObject? Before);
}
