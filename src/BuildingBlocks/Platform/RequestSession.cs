using System.Security.Claims;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Who is signed in on which device for this request, set by the session middleware (step 1.3a) after it checked that the
/// device, the user, their role and the shift are all still valid. Empty for anonymous and device-only endpoints.
/// Ids and roles only, never names or secrets in logs (N23).
/// </summary>
public sealed class RequestSession
{
    public bool IsSignedIn => StaffId is not null;

    public Guid? SessionId { get; private set; }

    public Guid? StaffId { get; private set; }

    public string DisplayName { get; private set; } = "";

    public IReadOnlyList<string> Roles { get; private set; } = [];

    public Guid? DeviceId { get; private set; }

    public string? DeviceKind { get; private set; }

    /// <summary>The device's care-area setting (ADR 0020 §2), <c>all</c> when none is set.</summary>
    public IReadOnlyList<string> DeviceCareAreas { get; private set; } = [CareAreas.All];

    /// <summary>The device's site; central roles read all sites but still sign in on a device at one.</summary>
    public Guid? SiteId { get; private set; }

    public DateTimeOffset ShiftExpiresAt { get; private set; }

    /// <summary>The read tools that this request may use: empty unless it came with a tool token (ADR 0044 §9).</summary>
    public IReadOnlyList<string> Tools { get; set; } = [];

    public bool IsCentral { get; private set; }

    /// <summary>Holds the Admin role with no site, so may administer every site's devices.</summary>
    public bool IsCentralAdmin { get; private set; }

    /// <summary>A paired waiting-room display: a device and its site, no staff member and no session.</summary>
    public bool IsDisplay { get; private set; }

    /// <summary>A paired staff wall board (ADR 0019 §10): like the display, a device and its site, no staff member and no session.</summary>
    public bool IsWallBoard { get; private set; }

    public void Set(Guid sessionId, Guid staffId, string displayName, IReadOnlyList<string> roles, bool isCentral,
        Guid deviceId, string deviceKind, Guid siteId, DateTimeOffset shiftExpiresAt, bool isCentralAdmin = false, string[]? careAreas = null)
    {
        DeviceCareAreas = CareAreas.Effective(careAreas);
        IsCentralAdmin = isCentralAdmin;
        SessionId = sessionId;
        StaffId = staffId;
        DisplayName = displayName;
        Roles = roles;
        IsCentral = isCentral;
        DeviceId = deviceId;
        DeviceKind = deviceKind;
        SiteId = siteId;
        ShiftExpiresAt = shiftExpiresAt;
    }

    /// <summary>A paired screen: <paramref name="kind"/> is <c>display</c> (waiting room) or <c>wall_board</c> (staff wall board).</summary>
    public void SetDisplay(Guid deviceId, Guid siteId, string kind = "display")
    {
        IsDisplay = kind == "display";
        IsWallBoard = kind == "wall_board";
        DeviceId = deviceId;
        DeviceKind = kind;
        SiteId = siteId;
    }

    /// <summary>A registered device with no staff session (a site-device read before sign-in): its kind and site only.</summary>
    public void SetDevice(Guid deviceId, Guid siteId, string kind)
    {
        DeviceId = deviceId;
        DeviceKind = kind;
        SiteId = siteId;
    }

    public bool InRole(string role) => Roles.Contains(role);

    /// <summary>
    /// The checked session as claims, for connections that outlive the request (the live hub reads its groups from these;
    /// SignalR copies the user, not the request's services, onto a long-polling connection). Ids only.
    /// </summary>
    public ClaimsPrincipal ToPrincipal()
    {
        var claims = new List<Claim>
        {
            new(LiveClaims.DeviceId, DeviceId!.Value.ToString()),
            new(LiveClaims.SiteId, SiteId!.Value.ToString()),
            new(LiveClaims.Audience, IsDisplay ? LiveClaims.DisplayAudience : IsWallBoard ? LiveClaims.WallAudience : IsCentral ? LiveClaims.CentralAudience : LiveClaims.BoardAudience),
        };
        if (SessionId is { } sessionId)
        {
            claims.Add(new(LiveClaims.SessionId, sessionId.ToString()));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "triagehub"));
    }
}

/// <summary>Claim names set by the session middleware from the checked session or display device.</summary>
public static class LiveClaims
{
    public const string SessionId = "th:session";
    public const string DeviceId = "th:device";
    public const string SiteId = "th:site";
    public const string Audience = "th:audience";
    public const string BoardAudience = "board";
    public const string DisplayAudience = "display";
    public const string WallAudience = "wall";
    public const string CentralAudience = "central";
}
