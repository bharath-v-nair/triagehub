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

    /// <summary>
    /// When this triage asked for the next one, kept because the state holds only the newest due time (study outcome "re-triage on
    /// time"). Null on a triage saved before 24 Dec 2026, and on a slip's triage not yet linked to a patient.
    /// </summary>
    public DateTimeOffset? RetriageDueAt { get; set; }

    /// <summary>Who recorded the triage: a nurse or a doctor (ADR 0022 §2).</summary>
    public Guid TriagedBy { get; init; }

    /// <summary>The role they triaged in: <c>Nurse</c> or <c>Doctor</c>. Reporting only; it never changes the rules' result (ADR 0022 §6).</summary>
    public required string TriagedByRole { get; init; }

    public Guid? EditorId { get; init; }

    public Guid RuleVersionId { get; init; }

    public required string Inputs { get; init; }

    public required string[] ValidationFlags { get; set; }

    public required string SuggestedZone { get; init; }

    public required string FiredRules { get; init; }

    public required string ConfirmedZone { get; init; }

    /// <summary>The joined reason text sent before ADR 0023 (and still by an older app); read-only history.</summary>
    public string? OverrideReason { get; init; }

    /// <summary>Why the zone was lowered (ADR 0023): one of <see cref="ZoneLowering.ReasonCodes"/>; null when not lowered.</summary>
    public string? OverrideReasonCode { get; init; }

    public string? OverrideNote { get; init; }

    /// <summary>The most urgent result of the server's evaluations; null when none could run.</summary>
    public string? ServerZone { get; init; }

    public Guid? ServerRuleVersionId { get; init; }

    /// <summary>The evaluator output per version the server ran, for safety review.</summary>
    public required string ServerResult { get; init; }

    public bool MismatchFlag { get; init; }

    public bool Offline { get; init; }

    /// <summary>The offline tablet's own id for the arrival, when the triage came from a token-linked stub (ADR 0015 B4).</summary>
    public Guid? StubArrivalId { get; init; }

    /// <summary>The device that sent it (ADR 0037); null for rows from before and for imports.</summary>
    public Guid? DeviceId { get; init; }

    /// <summary>The nurse's optional short note on a re-triage (ADR 0020 §5): plain text, drives no rule, kept whole (flagged over 280 characters).</summary>
    public string? Remark { get; init; }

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

    /// <summary>registered, triaged, seen, decided, closed.</summary>
    public required string Stage { get; set; }

    /// <summary>waiting, in_treatment, awaiting_death_confirmation, decided (a disposition, still in the ED), closed (left the ED) (LLD §4.3, ADR 0025).</summary>
    public required string Status { get; set; }

    public string MlcStatus { get; set; } = "none";

    public bool IsPregnant { get; set; }

    public bool HasDrugAllergy { get; set; }

    public DateTimeOffset? FirstDoctorAt { get; set; }

    /// <summary>The doctor who has taken the arrival ("With" on the board): the applied doctor contact, else the first assessment's author (ADR 0020 §3).</summary>
    public Guid? ResponsibleDoctorId { get; set; }

    public Guid? LatestTriageId { get; set; }

    /// <summary>Counted calls since the patient was last known to be here (ADR 0026); 3 or more is "presumed left".</summary>
    public int UnansweredCalls { get; set; }

    /// <summary>The latest counted call; a call within 2 minutes of it is not counted (ADR 0026 §1).</summary>
    public DateTimeOffset? LastCalledAt { get; set; }

    /// <summary>The latest time the patient was known to be here (still here, a triage, a doctor contact or note); calls at or before it are not counted (ADR 0026 §4).</summary>
    public DateTimeOffset? LastPresentAt { get; set; }
}

/// <summary>
/// First doctor contact (ADR 0020 §3), by the doctor or entered by a nurse for a named doctor; append-only: a correction is a
/// new row pointing at the original. Every row is kept; only an <see cref="Applied"/> one changes the arrival (fail safe: an
/// entry that cannot be trusted leaves it "not seen"). Both <see cref="PerformedAt"/> and <see cref="EnteredAt"/> are kept so the
/// trial analysis can measure entry lag (hazard H28).
/// </summary>
internal sealed class DoctorContact
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    public Guid DoctorId { get; init; }

    /// <summary>When the contact happened (device time, corrected for clock skew).</summary>
    public DateTimeOffset PerformedAt { get; init; }

    /// <summary>When it was entered on the device (corrected for clock skew); the server's receipt time when not sent.</summary>
    public DateTimeOffset EnteredAt { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public Guid EnteredBy { get; init; }

    /// <summary>Nurse or Doctor.</summary>
    public required string EnteredByRole { get; init; }

    public Guid? AmendsId { get; init; }

    public string? AmendReason { get; init; }

    public bool Applied { get; init; }

    /// <summary>e.g. <c>doctor_not_on_shift</c>, <c>performed_over_60_min_before_entry</c>, <c>performed_at_in_future</c> (ADR 0015 B6).</summary>
    public required string[] ValidationFlags { get; init; }

    public string? Signature { get; init; }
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

/// <summary>
/// The patient physically left the ED (ADR 0025), one per arrival, after the disposition; only this closes the arrival. Recorded by a
/// nurse or a doctor; an absconded disposition writes it at the same time. Append-only. The one exit with no disposition is
/// <see cref="Kind"/> <c>lwbs</c>: left without being seen, confirmed by a nurse after 3 unanswered calls or 24 h (ADR 0026).
/// </summary>
internal sealed class EdExit
{
    public Guid ArrivalId { get; init; }

    /// <summary><c>after_decision</c> (ADR 0025) or <c>lwbs</c> (ADR 0026).</summary>
    public string Kind { get; init; } = "after_decision";

    public Guid SiteId { get; init; }

    public DateTimeOffset At { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public Guid RecordedBy { get; init; }

    /// <summary>Nurse or Doctor.</summary>
    public required string RecordedByRole { get; init; }

    /// <summary>e.g. <c>clock_skew</c>, <c>left_before_decision</c>, <c>migrated_combined_disposition</c>.</summary>
    public required string[] ValidationFlags { get; init; }

    public string? Signature { get; init; }
}

/// <summary>The doctor's assessment (ADR 0017); append-only: a correction is a new row with <see cref="SupersedesId"/> and a reason.</summary>
internal sealed class DoctorAssessment
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    /// <summary>trauma (a–e) or medical (rs, cvs, cns, pa, local).</summary>
    public required string Kind { get; init; }

    /// <summary>Each finding as <c>{text, nad}</c>, keyed by the kind's sections.</summary>
    public required string Findings { get; init; }

    public string? ProvisionalDiagnosis { get; init; }

    /// <summary>The device time, corrected for clock skew (review S3).</summary>
    public DateTimeOffset PerformedAt { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public Guid DoctorId { get; init; }

    public Guid? SupersedesId { get; init; }

    public string? AmendReason { get; init; }

    /// <summary>e.g. <c>amend_reason_missing</c>, <c>supersedes_unknown</c>, <c>after_disposition</c> (ADR 0015 B6).</summary>
    public required string[] ValidationFlags { get; init; }

    public string? Signature { get; init; }
}

/// <summary>What was given or done in the ED (ADR 0017); append-only: an amendment is a new row pointing at the original.</summary>
internal sealed class TreatmentEntry
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    public required string What { get; init; }

    public string? DoseRoute { get; init; }

    public DateTimeOffset GivenAt { get; init; }

    public Guid GivenBy { get; init; }

    public Guid RecordedBy { get; init; }

    public DateTimeOffset RecordedAt { get; init; }

    public Guid? AmendsId { get; init; }

    public string? AmendReason { get; init; }

    public required string[] ValidationFlags { get; init; }

    public string? Signature { get; init; }
}

/// <summary>One Call of a waiting patient, or "still here" (ADR 0026); append-only. <see cref="Counted"/> false: within 2 minutes of the last counted call.</summary>
internal sealed class PatientCall
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    /// <summary>called, still_here.</summary>
    public required string Action { get; init; }

    public bool Counted { get; init; }

    public Guid ByStaffId { get; init; }

    /// <summary>Nurse or Doctor.</summary>
    public required string Role { get; init; }

    public DateTimeOffset At { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public required string[] ValidationFlags { get; init; }

    public string? Signature { get; init; }
}

/// <summary>One MLC action (ADR 0017); append-only. <see cref="Status"/> is the arrival's MLC status after it.</summary>
internal sealed class MlcEvent
{
    public Guid Id { get; init; }

    public Guid ArrivalId { get; init; }

    public Guid SiteId { get; init; }

    /// <summary>raised, confirmed, cleared.</summary>
    public required string Action { get; init; }

    public required string Status { get; init; }

    public Guid ByStaffId { get; init; }

    public required string Role { get; init; }

    public DateTimeOffset At { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public string? Note { get; init; }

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

    public DbSet<EdExit> Exits => Set<EdExit>();

    public DbSet<DoctorAssessment> Assessments => Set<DoctorAssessment>();

    public DbSet<TreatmentEntry> Treatments => Set<TreatmentEntry>();

    public DbSet<MlcEvent> MlcEvents => Set<MlcEvent>();

    public DbSet<DoctorContact> Contacts => Set<DoctorContact>();

    public DbSet<PatientCall> Calls => Set<PatientCall>();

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
                table.HasCheckConstraint("ck_triage_triaged_by_role", "triaged_by_role in ('Nurse', 'Doctor')");
                table.HasCheckConstraint("ck_triage_override_reason_code",
                    "override_reason_code in ('remeasured_normal', 'normal_for_patient', 'wrong_reading', 'doctor_advised', 'clinical_judgement', 'other')");
            });
            triage.Property(t => t.Id).ValueGeneratedNever();
            // Per site: a stub id that is another site's arrival id must not collide with (or reveal) that site's triages.
            triage.HasIndex(t => new { t.SiteId, t.ArrivalId, t.Seq }).IsUnique();
            // The overview's lowering rate reads every triage by site and clinical time (ADR 0023 §6); a merged stub is found by its stub id.
            triage.HasIndex(t => new { t.SiteId, t.ClinicalAt });
            triage.HasIndex(t => new { t.SiteId, t.StubArrivalId }).HasFilter("stub_arrival_id is not null");
            triage.Property(t => t.Inputs).HasColumnType("jsonb").IsIdentifying();
            triage.Property(t => t.FiredRules).HasColumnType("jsonb");
            triage.Property(t => t.ServerResult).HasColumnType("jsonb");
            triage.Property(t => t.OverrideReason).IsIdentifying();
            triage.Property(t => t.OverrideNote).IsIdentifying();
            triage.Property(t => t.Remark).IsIdentifying();
        });
        modelBuilder.Entity<ArrivalState>(state =>
        {
            state.ToTable("arrival_state", table =>
            {
                table.HasCheckConstraint("ck_arrival_state_zone", "current_zone in ('red', 'yellow', 'green', 'black')");
                table.HasCheckConstraint("ck_arrival_state_stage", "stage in ('registered', 'triaged', 'seen', 'decided', 'closed')");
                table.HasCheckConstraint("ck_arrival_state_status", "status in ('waiting', 'in_treatment', 'awaiting_death_confirmation', 'decided', 'closed')");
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
        modelBuilder.Entity<EdExit>(exit =>
        {
            exit.ToTable("ed_exit", table =>
            {
                table.HasCheckConstraint("ck_ed_exit_role", "recorded_by_role in ('Nurse', 'Doctor')");
                table.HasCheckConstraint("ck_ed_exit_kind", "kind in ('after_decision', 'lwbs')");
            });
            exit.Property(e => e.Kind).HasDefaultValue("after_decision");
            exit.HasKey(e => e.ArrivalId);
            exit.Property(e => e.ArrivalId).ValueGeneratedNever();
        });
        modelBuilder.Entity<DoctorAssessment>(assessment =>
        {
            assessment.ToTable("doctor_assessment", table => table.HasCheckConstraint("ck_doctor_assessment_kind", "kind in ('trauma', 'medical')"));
            assessment.Property(a => a.Id).ValueGeneratedNever();
            assessment.HasIndex(a => new { a.ArrivalId, a.PerformedAt });
            assessment.Property(a => a.Findings).HasColumnType("jsonb").IsIdentifying();
            assessment.Property(a => a.ProvisionalDiagnosis).IsIdentifying();
            assessment.Property(a => a.AmendReason).IsIdentifying();
        });
        modelBuilder.Entity<TreatmentEntry>(entry =>
        {
            entry.ToTable("treatment_entry");
            entry.Property(t => t.Id).ValueGeneratedNever();
            entry.HasIndex(t => new { t.ArrivalId, t.GivenAt });
            entry.Property(t => t.What).IsIdentifying();
            entry.Property(t => t.DoseRoute).IsIdentifying();
            entry.Property(t => t.AmendReason).IsIdentifying();
        });
        modelBuilder.Entity<MlcEvent>(mlc =>
        {
            mlc.ToTable("mlc_event", table =>
            {
                table.HasCheckConstraint("ck_mlc_event_action", "action in ('raised', 'confirmed', 'cleared')");
                table.HasCheckConstraint("ck_mlc_event_status", "status in ('none', 'possible', 'confirmed', 'cleared')");
            });
            mlc.Property(m => m.Id).ValueGeneratedNever();
            mlc.HasIndex(m => new { m.ArrivalId, m.At });
            mlc.Property(m => m.Note).IsIdentifying();
        });
        modelBuilder.Entity<PatientCall>(call =>
        {
            call.ToTable("patient_call", table =>
            {
                table.HasCheckConstraint("ck_patient_call_action", "action in ('called', 'still_here')");
                table.HasCheckConstraint("ck_patient_call_role", "role in ('Nurse', 'Doctor')");
            });
            call.Property(c => c.Id).ValueGeneratedNever();
            call.HasIndex(c => new { c.ArrivalId, c.At });
        });
        modelBuilder.Entity<DoctorContact>(contact =>
        {
            contact.ToTable("doctor_contact", table => table.HasCheckConstraint("ck_doctor_contact_role", "entered_by_role in ('Nurse', 'Doctor')"));
            contact.Property(c => c.Id).ValueGeneratedNever();
            contact.HasIndex(c => new { c.ArrivalId, c.ReceivedAt });
            contact.Property(c => c.AmendReason).IsIdentifying();
        });
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Used by <c>dotnet ef</c> to add migrations and build the migration bundle.</summary>
internal sealed class TriageDbContextDesignTimeFactory : IDesignTimeDbContextFactory<TriageDbContext>
{
    public TriageDbContext CreateDbContext(string[] args) => new(ModuleDatabase.DesignTimeOptions<TriageDbContext>(TriageDbContext.Schema));
}
