using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>One row per AI call, whatever the outcome: who, which feature and prompt, tokens and estimated cost. Never content.</summary>
internal sealed class AiCall
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public Guid StaffId { get; init; }

    public required string Feature { get; init; }

    public required string PromptVersion { get; init; }

    public required string Model { get; init; }

    /// <summary>suggested, fallback, off, over_budget.</summary>
    public required string Outcome { get; init; }

    public int Attempts { get; init; }

    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    public decimal EstimatedCostUsd { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Names of the fields the model suggested (schema-checked names, never values): the ones staff may review.</summary>
    public string[] Fields { get; init; } = [];

    public int DurationMs { get; init; }
}

/// <summary>The suggestion ledger: what a person did with one suggested field of one call.</summary>
internal sealed class SuggestionReview
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public Guid CallId { get; init; }

    public required string Feature { get; init; }

    public required string Field { get; init; }

    /// <summary>accepted, edited, rejected.</summary>
    public required string Decision { get; init; }

    public Guid StaffId { get; init; }

    public DateTimeOffset ReviewedAt { get; init; }
}

/// <summary>A feature switched on or off at one site. No row means the configured default.</summary>
internal sealed class FeatureSwitch
{
    public Guid SiteId { get; init; }

    public required string Feature { get; init; }

    public bool Enabled { get; set; }

    public string? Reason { get; set; }

    public Guid ChangedBy { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

internal sealed class AiDbContext(DbContextOptions<AiDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "ai";

    public DbSet<AiCall> Calls => Set<AiCall>();

    public DbSet<SuggestionReview> Reviews => Set<SuggestionReview>();

    public DbSet<FeatureSwitch> Switches => Set<FeatureSwitch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<AiCall>(call =>
        {
            call.ToTable("call", table =>
                table.HasCheckConstraint("ck_call_outcome", "outcome in ('suggested', 'fallback', 'off', 'over_budget')"));
            call.Property(c => c.EstimatedCostUsd).HasPrecision(12, 6);
            call.HasIndex(c => new { c.SiteId, c.Feature, c.StartedAt });
            call.HasIndex(c => new { c.StaffId, c.Feature, c.StartedAt });
        });
        modelBuilder.Entity<SuggestionReview>(review =>
        {
            review.ToTable("suggestion_review", table =>
                table.HasCheckConstraint("ck_suggestion_review_decision", "decision in ('accepted', 'edited', 'rejected')"));
            review.HasIndex(r => new { r.CallId, r.Field }).IsUnique();
            review.HasIndex(r => new { r.SiteId, r.Feature, r.ReviewedAt });
            review.HasOne<AiCall>().WithMany().HasForeignKey(r => r.CallId);
        });
        modelBuilder.Entity<FeatureSwitch>(featureSwitch =>
        {
            featureSwitch.ToTable("feature_switch");
            featureSwitch.HasKey(s => new { s.SiteId, s.Feature });
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class AiDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AiDbContext>
{
    public AiDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<AiDbContext>(AiDbContext.Schema));
}
