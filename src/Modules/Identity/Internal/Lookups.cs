using Npgsql;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// Device kinds. A screen (the waiting-room display, the staff wall board of ADR 0019 §10) is paired with a code, reads with its
/// device credential alone and never hosts a staff sign-in.
/// </summary>
internal static class DeviceKinds
{
    public const string Display = "display";
    public const string WallBoard = "wall_board";

    public static readonly string[] All = ["tablet", "desk", "workstation", Display, "laptop", WallBoard];

    public static bool IsScreen(string kind) => kind is Display or WallBoard;
}

internal sealed record DeviceInfo(Guid Id, Guid SiteId, string Kind, bool Revoked, string[]? CareAreas = null);

internal sealed record RoleInfo(string Role, Guid? SiteId);

internal sealed record StaffInfo(Guid Id, string UserName, string DisplayName, bool IsActive, string? PasswordHash, string? TotpSecret, IReadOnlyList<RoleInfo> Roles)
{
    /// <summary>Roles valid now that count on this device: central roles anywhere, site roles only at the device's own site.</summary>
    public IReadOnlyList<RoleInfo> EligibleOn(DeviceInfo device) => [.. Roles.Where(r => r.SiteId is null || r.SiteId == device.SiteId)];
}

/// <summary>Reads for the pre-scope checks; every method runs in a system transaction (see <see cref="SystemWork"/>).</summary>
internal static class Lookups
{
    public static async Task<DeviceInfo?> FindDeviceAsync(RequestTransaction tx, string credentialHash, CancellationToken cancel)
    {
        await using var command = tx.CreateCommand("select id, site_id, kind, revoked_at is not null, care_areas from identity.device where credential_hash = $1", credentialHash);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel)
            ? new DeviceInfo(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetFieldValue<string[]>(4))
            : null;
    }

    public static Task<StaffInfo?> FindStaffByUserNameAsync(RequestTransaction tx, string userName, DateTimeOffset now, CancellationToken cancel) =>
        FindStaffAsync(tx, "s.user_name = $1", userName, now, cancel);

    public static Task<StaffInfo?> FindStaffByIdAsync(RequestTransaction tx, Guid id, DateTimeOffset now, CancellationToken cancel) =>
        FindStaffAsync(tx, "s.id = $1", id, now, cancel);

    /// <summary>The active staff member holding a role at a site (or centrally), for the demo role switcher.</summary>
    public static async Task<StaffInfo?> FindDemoStaffAsync(RequestTransaction tx, string role, Guid siteId, DateTimeOffset now, CancellationToken cancel)
    {
        await using var command = tx.CreateCommand("""
            select s.id from identity.staff s join identity.staff_role r on r.staff_id = s.id
             where s.is_active and r.role = $1 and (r.site_id = $2 or r.site_id is null)
               and r.valid_from <= $3 and (r.valid_to is null or r.valid_to > $3)
             order by r.site_id nulls first, s.user_name limit 1
            """, role, siteId, now);
        return await command.ExecuteScalarAsync(cancel) is Guid id ? await FindStaffByIdAsync(tx, id, now, cancel) : null;
    }

    private static async Task<StaffInfo?> FindStaffAsync(RequestTransaction tx, string where, object key, DateTimeOffset now, CancellationToken cancel)
    {
        (Guid Id, string UserName, string DisplayName, bool IsActive, string? PasswordHash, string? TotpSecret)? staff = null;
        await using (var command = tx.CreateCommand(
            $"select id, user_name, display_name, is_active, password_hash, totp_secret from identity.staff s where {where}", key))
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            if (await reader.ReadAsync(cancel))
            {
                staff = (reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5));
            }
        }

        if (staff is not { } found)
        {
            return null;
        }

        var roles = new List<RoleInfo>();
        await using (var command = tx.CreateCommand("""
            select role, site_id from identity.staff_role
             where staff_id = $1 and valid_from <= $2 and (valid_to is null or valid_to > $2) order by role
            """, found.Id, now))
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                roles.Add(new RoleInfo(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetGuid(1)));
            }
        }

        return new StaffInfo(found.Id, found.UserName, found.DisplayName, found.IsActive, found.PasswordHash, found.TotpSecret, roles);
    }
}
