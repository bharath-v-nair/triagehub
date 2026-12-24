using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Rules.Contracts;

namespace TriageHub.Modules.Rules.Internal;

internal sealed class RuleVersion
{
    public Guid Id { get; init; }

    public required string RuleSet { get; init; }

    public int VersionNo { get; init; }

    /// <summary>draft, published or retired.</summary>
    public required string Status { get; init; }

    public required string Definition { get; init; }

    public required string RetriageMinutes { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }
}

internal sealed class SiteRuleRollout
{
    public Guid SiteId { get; init; }

    public Guid RuleVersionId { get; init; }

    public DateTimeOffset EffectiveFrom { get; init; }
}

internal sealed class RulesDbContext(DbContextOptions<RulesDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction), IRuleVersions
{
    public const string Schema = "rules";

    /// <summary>Version 1 (the G.O. form, ADR 0015 B2), inserted by the first migration from <c>rules/v1/rule-set.json</c>.</summary>
    public static readonly Guid Version1 = Guid.Parse("01930000-0010-7000-8000-000000000001");

    /// <summary>Version 2 (step R1: "No pulse", cervical-spine answer), inserted by migration <c>RuleVersion2</c> from <c>rules/v2/rule-set.json</c>.</summary>
    public static readonly Guid Version2 = Guid.Parse("01930000-0010-7000-8000-000000000002");

    public DbSet<RuleVersion> Versions => Set<RuleVersion>();

    public DbSet<SiteRuleRollout> Rollouts => Set<SiteRuleRollout>();

    public DbSet<RuleDraft> Drafts => Set<RuleDraft>();

    public async Task<RuleVersionInfo?> FindAsync(Guid ruleVersionId, CancellationToken cancellationToken) =>
        Info(await Versions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == ruleVersionId && v.Status != "draft", cancellationToken));

    public async Task<RuleVersionInfo?> InEffectAsync(Guid siteId, DateTimeOffset at, CancellationToken cancellationToken) =>
        Info(await Rollouts.AsNoTracking()
            .Where(r => r.SiteId == siteId && r.EffectiveFrom <= at)
            .OrderByDescending(r => r.EffectiveFrom)
            .Join(Versions.Where(v => v.Status != "draft"), r => r.RuleVersionId, v => v.Id, (_, v) => v)
            .FirstOrDefaultAsync(cancellationToken));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<RuleVersion>(version =>
        {
            version.ToTable("rule_version", table => table.HasCheckConstraint("ck_rule_version_status", "status in ('draft', 'published', 'retired')"));
            version.Property(v => v.Id).ValueGeneratedNever();
            version.Property(v => v.Definition).HasColumnType("jsonb");
            version.Property(v => v.RetriageMinutes).HasColumnType("jsonb");
            version.HasIndex(v => new { v.RuleSet, v.VersionNo }).IsUnique();
        });
        modelBuilder.Entity<SiteRuleRollout>(rollout =>
        {
            rollout.ToTable("site_rule_rollout");
            rollout.HasKey(r => new { r.SiteId, r.RuleVersionId });
            rollout.HasOne<RuleVersion>().WithMany().HasForeignKey(r => r.RuleVersionId).OnDelete(DeleteBehavior.Restrict);
            rollout.HasIndex(r => new { r.SiteId, r.EffectiveFrom });
        });
        modelBuilder.Entity<RuleDraft>(draft =>
        {
            draft.ToTable("draft", t =>
            {
                t.HasCheckConstraint("ck_draft_status", "status in ('editing', 'submitted', 'published', 'discarded')");
                t.HasCheckConstraint("ck_draft_signed", "(status = 'published') = (signed_at is not null) and (signed_at is null) = (signed_by is null) and signed_by is distinct from author_id");
            });
            draft.Property(d => d.Id).ValueGeneratedNever();
            foreach (var json in new[] { nameof(RuleDraft.Definition), nameof(RuleDraft.Reasons), nameof(RuleDraft.Expected) })
            {
                // The audit row of an edit names the rule and its numbers; the whole rule set and free text stay out.
                draft.Property<string>(json).HasColumnType("jsonb").IsIdentifying();
            }

            draft.Property(d => d.ReturnNote).IsIdentifying();
            draft.HasOne<RuleVersion>().WithMany().HasForeignKey(d => d.BasedOn).OnDelete(DeleteBehavior.Restrict);
        });
        base.OnModelCreating(modelBuilder);
    }

    /// <summary>A rule version file embedded from <c>rules/</c>, as the migrations insert it.</summary>
    internal static string Embedded(string resource)
    {
        using var stream = typeof(RulesDbContext).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded rule file {resource} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static RuleVersionInfo? Info(RuleVersion? version) => version is null ? null
        : new(version.Id, version.VersionNo, version.Definition, JsonSerializer.Deserialize<Dictionary<string, int>>(version.RetriageMinutes)!);
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class RulesDbContextDesignTimeFactory : IDesignTimeDbContextFactory<RulesDbContext>
{
    public RulesDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<RulesDbContext>(RulesDbContext.Schema));
}
