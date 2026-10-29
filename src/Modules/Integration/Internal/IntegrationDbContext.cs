using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Integration.Internal;

/// <summary>One per arrival: the FHIR-shaped summary sent to eHealth after the disposition (ADR 0017, LLD §4.9). Never deleted.</summary>
internal sealed class VisitSummary
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    public string? Uhid { get; set; }

    /// <summary>FHIR Bundle (Encounter, Observations, Condition) as JSON.</summary>
    public required string Payload { get; set; }

    /// <summary>queued, sent, failed (after <see cref="EhealthSummarySender.MaxAttempts"/>; re-queued by hand), uhid_pending.</summary>
    public required string Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset QueuedAt { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>The exception type of the last failed send; never its message, which may carry data.</summary>
    public string? LastError { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public string? AdapterRef { get; set; }
}

internal sealed class IntegrationDbContext(DbContextOptions<IntegrationDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "integration";

    public DbSet<VisitSummary> VisitSummaries => Set<VisitSummary>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<VisitSummary>(summary =>
        {
            summary.ToTable("ehealth_visit_summary", table =>
                table.HasCheckConstraint("ck_ehealth_visit_summary_status", "status in ('queued', 'sent', 'failed', 'uhid_pending')"));
            summary.HasIndex(s => s.ArrivalId).IsUnique();
            summary.HasIndex(s => new { s.Status, s.NextAttemptAt });
            summary.Property(s => s.Uhid).IsIdentifying();
            summary.Property(s => s.Payload).HasColumnType("jsonb").IsIdentifying();
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class IntegrationDbContextDesignTimeFactory : IDesignTimeDbContextFactory<IntegrationDbContext>
{
    public IntegrationDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<IntegrationDbContext>(IntegrationDbContext.Schema));
}
