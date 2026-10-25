using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Audit.Internal;

/// <summary>
/// Owns <c>audit.audit_log</c> (ADR 0011). Rows are written by the building blocks' audit writer with SQL, so the context
/// maps no entities; the table is partitioned by month and hashed by trigger, which the migration sets up in SQL.
/// The search screen (S10, Phase 2) reads it.
/// </summary>
internal sealed class AuditDbContext(DbContextOptions<AuditDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "audit";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class AuditDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<AuditDbContext>(AuditDbContext.Schema));
}
