namespace TriageHub.Modules.Identity.Internal;

/// <summary>A staff member; sign-in credentials arrive with step 1.3.</summary>
internal sealed class Staff
{
    public Guid Id { get; init; }

    public required string UserName { get; init; }

    public required string DisplayName { get; init; }

    public bool IsActive { get; init; }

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

    public DateTimeOffset CreatedAt { get; init; }
}
