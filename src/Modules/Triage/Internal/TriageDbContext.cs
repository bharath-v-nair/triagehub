using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>One triage or re-triage; append-only (ADR 0005): the runtime roles have no update or delete grant.</summary>
internal sealed class TriageRecord
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    public int Seq { get; init; }

    /// <summary>When it happened, by the device clock, as sent.</summary>
    public DateTimeOffset PerformedAt { get; init; }

    /// <summary><see cref="PerformedAt"/> corrected for clock skew over 2 minutes (review S3); orders triages and sets due times.</summary>
    public DateTimeOffset ClinicalAt { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public Guid NurseId { get; init; }

    public Guid? EditorId { get; init; }

    public Guid RuleVersionId { get; init; }

    public required string Inputs { get; init; }

    public required string[] ValidationFlags { get; init; }

    public required string SuggestedZone { get; init; }

    public required string FiredRules { get; init; }

    public required string ConfirmedZone { get; init; }

    public string? OverrideReason { get; init; }

    /// <summary>The most urgent result of the server's evaluations; null when none could run.</summary>
    public string? ServerZone { get; init; }

    public Guid? ServerRuleVersionId { get; init; }

    /// <summary>The evaluator output per version the server ran, for safety review.</summary>
    public required string ServerResult { get; init; }

    public bool MismatchFlag { get; init; }

    public bool Offline { get; init; }

    /// <summary>The offline tablet's own id for the arrival, when the triage came from a token-linked stub (ADR 0015 B4).</summary>
    public Guid? StubArrivalId { get; init; }

    public string? Signature { get; init; }
}

/// <summary>Triage-owned derived state (ADR 0015 B8); never bumps <c>arrival.version</c>.</summary>
internal sealed class ArrivalState
{
    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    public string? CurrentZone { get; set; }

    public DateTimeOffset? CurrentZoneAt { get; set; }

    public DateTimeOffset? NextRetriageDueAt { get; set; }

    /// <summary>registered, triaged, seen, closed.</summary>
    public required string Stage { get; set; }

    /// <summary>waiting, in_treatment, awaiting_death_confirmation, closed (LLD §4.3).</summary>
    public required string Status { get; set; }

    public string MlcStatus { get; set; } = "none";

    public bool IsPregnant { get; set; }

    public bool HasDrugAllergy { get; set; }

    public DateTimeOffset? FirstDoctorAt { get; set; }

    public Guid? LatestTriageId { get; set; }
}

/// <summary>One per arrival, by a doctor (ADR 0015 B7, ADR 0017); a second one is a <c>sync_conflict</c> row, never an update.</summary>
internal sealed class Disposition
{
    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    public required string Kind { get; init; }

    public DateTimeOffset At { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public Guid DoctorId { get; init; }

    public DateTimeOffset? FirstDoctorAt { get; init; }

    public string? Note { get; init; }

    /// <summary>e.g. <c>clock_skew</c> (review S3).</summary>
    public required string[] ValidationFlags { get; init; }

    public string? Signature { get; init; }
}

internal sealed class TriageDbContext(DbContextOptions<TriageDbContext> options, RequestTransaction? requestTransaction = null)
    : ModuleDbContext(options, requestTransaction)
{
    public const string Schema = "triage";

    public DbSet<TriageRecord> Triages => Set<TriageRecord>();

    public DbSet<ArrivalState> States => Set<ArrivalState>();

    public DbSet<Disposition> Dispositions => Set<Disposition>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<TriageRecord>(triage =>
        {
            triage.ToTable("triage", table =>
            {
                table.HasCheckConstraint("ck_triage_suggested_zone", "suggested_zone in ('red', 'yellow', 'green', 'incomplete')");
                table.HasCheckConstraint("ck_triage_confirmed_zone", "confirmed_zone in ('red', 'yellow', 'green')");
                table.HasCheckConstraint("ck_triage_server_zone", "server_zone in ('red', 'yellow', 'green', 'incomplete')");
            });
            triage.Property(t => t.Id).ValueGeneratedNever();
            // Per site: a stub id that is another site's arrival id must not collide with (or reveal) that site's triages.
            triage.HasIndex(t => new { t.SiteId, t.ArrivalId, t.Seq }).IsUnique();
            triage.Property(t => t.Inputs).HasColumnType("jsonb").IsIdentifying();
            triage.Property(t => t.FiredRules).HasColumnType("jsonb");
            triage.Property(t => t.ServerResult).HasColumnType("jsonb");
            triage.Property(t => t.OverrideReason).IsIdentifying();
        });
        modelBuilder.Entity<ArrivalState>(state =>
        {
            state.ToTable("arrival_state", table =>
            {
                table.HasCheckConstraint("ck_arrival_state_zone", "current_zone in ('red', 'yellow', 'green', 'black')");
                table.HasCheckConstraint("ck_arrival_state_stage", "stage in ('registered', 'triaged', 'seen', 'closed')");
                table.HasCheckConstraint("ck_arrival_state_status", "status in ('waiting', 'in_treatment', 'awaiting_death_confirmation', 'closed')");
            });
            state.HasKey(s => s.ArrivalId);
            state.Property(s => s.ArrivalId).ValueGeneratedNever();
            state.HasIndex(s => new { s.SiteId, s.Status, s.CurrentZone });
            state.HasIndex(s => new { s.SiteId, s.NextRetriageDueAt }).HasFilter("status <> 'closed'");
        });
        modelBuilder.Entity<Disposition>(disposition =>
        {
            disposition.ToTable("disposition", table => table.HasCheckConstraint("ck_disposition_kind",
                "kind in ('admitted_ward', 'admitted_icu', 'discharged', 'referred_higher_centre', 'lama_dama', 'absconded', 'died_in_ed', 'brought_dead', 'sent_to_op_fast_track')"));
            disposition.HasKey(d => d.ArrivalId);
            disposition.Property(d => d.ArrivalId).ValueGeneratedNever();
            disposition.Property(d => d.Note).IsIdentifying();
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class TriageDbContextDesignTimeFactory : IDesignTimeDbContextFactory<TriageDbContext>
{
    public TriageDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<TriageDbContext>(TriageDbContext.Schema));
}
