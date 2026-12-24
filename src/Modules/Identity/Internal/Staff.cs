namespace TriageHub.Modules.Identity.Internal;

/// <summary>A staff member. Credentials are written only by the system role (admin jobs, seed); the API reads them to sign in.</summary>
internal sealed class Staff
{
    public Guid Id { get; init; }

    public required string UserName { get; init; }

    public required string DisplayName { get; init; }

    public bool IsActive { get; init; }

    /// <summary>ASP.NET Core Identity password hash (PBKDF2); null until the admin sets a password.</summary>
    public string? PasswordHash { get; init; }

    /// <summary>Base32 TOTP secret, central roles only (ADR 0009); null until the admin enrols one.</summary>
    public string? TotpSecret { get; init; }

    /// <summary>The 30-second step of the last one-time code that signed in; that code and older ones are refused.</summary>
    public long? TotpStep { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>A role held at one site, or across sites for central roles (no site).</summary>
internal sealed class StaffRole
{
    public Guid Id { get; init; }

    public Guid StaffId { get; init; }

    public required string Role { get; init; }

    public Guid? SiteId { get; init; }

    public DateTimeOffset ValidFrom { get; init; }

    public DateTimeOffset? ValidTo { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>An enrolled device at one site (ADR 0009).</summary>
internal sealed class Device
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public required string Kind { get; init; }

    public required string Label { get; init; }

    public string? CredentialHash { get; init; }

    public DateTimeOffset EnrolledAt { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    public DateTimeOffset? LastSeenAt { get; init; }

    /// <summary>The care-area setting (ADR 0020 §2); null until an admin sets one (the device then shows everything).</summary>
    public string[]? CareAreas { get; init; }

    /// <summary>Commands waiting on the device at its last report (<c>X-Sync-Backlog</c>); null until it first reports (S7, N33).</summary>
    public int? SyncBacklog { get; init; }

    /// <summary>When the oldest of those commands was saved, on server time; null when the backlog is 0 or unknown.</summary>
    public DateTimeOffset? SyncOldestAt { get; init; }

    /// <summary>When the device last reported its backlog (throttled to once a minute while it does not change).</summary>
    public DateTimeOffset? SyncReportedAt { get; init; }

    /// <summary>The browser granted persistent storage (<c>navigator.storage.persist()</c>, hazard H7); null until reported.</summary>
    public bool? StoragePersisted { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// One staff member's shift sign-in on one device (ADR 0009, ADR 0015 B5): at most one open row per staff and device.
/// The session cookie holds a random token; only its SHA-256 is stored, and it changes at every resume.
/// </summary>
internal sealed class DeviceSession
{
    public Guid Id { get; init; }

    public Guid SiteId { get; init; }

    public Guid DeviceId { get; init; }

    public Guid StaffId { get; init; }

    public DateTimeOffset ShiftStartedAt { get; init; }

    /// <summary>Shift start + 12 h; after this a full password sign-in is needed.</summary>
    public DateTimeOffset ExpiresAt { get; init; }

    public required string TokenHash { get; set; }

    /// <summary>PBKDF2 hash of the 4-digit PIN; null for central roles (they resume with the password) and demo sessions.</summary>
    public string? PinHash { get; init; }

    public int PinFailures { get; set; }

    public DateTimeOffset? PinBlockedAt { get; set; }

    /// <summary>When the PIN was last re-entered for a step-up (ADR 0027 §2); one use, cleared when a death decision takes it.</summary>
    public DateTimeOffset? PinConfirmedAt { get; set; }

    /// <summary>The one tool token of this session (ADR 0044 §9), its end and the read tools it opens; a new one replaces it.</summary>
    public string? ToolTokenHash { get; set; }

    public DateTimeOffset? ToolTokenExpiresAt { get; set; }

    public string[]? ToolNames { get; set; }

    /// <summary>Public key (JWK) of the per-shift signing key, used to check offline commands on sync.</summary>
    public string? OfflinePublicKey { get; init; }

    public DateTimeOffset LastActivityAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// A one-time code that enrols a device: made by an admin for a known site, or shown by a display that is waiting to be
/// paired (<see cref="SecretHash"/> set, site null until the admin types the code). Only hashes are stored.
/// Touched only by the system role.
/// </summary>
internal sealed class DeviceEnrolment
{
    public Guid Id { get; init; }

    public Guid? SiteId { get; init; }

    public required string Kind { get; init; }

    public string? Label { get; init; }

    public required string CodeHash { get; init; }

    public string? SecretHash { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? UsedAt { get; init; }

    public Guid? DeviceId { get; init; }

    public Guid? CreatedBy { get; init; }

    /// <summary>The care-area setting the enrolled device starts with (ADR 0020 §2).</summary>
    public string[]? CareAreas { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
