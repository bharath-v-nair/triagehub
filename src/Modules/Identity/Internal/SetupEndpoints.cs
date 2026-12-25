using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// S18 setup (ADR 0036): the central admin, or a hospital admin for one hospital (ADR 0049), lists staff and devices, adds a person,
/// changes their roles, gives a new password and blocks or unblocks them. Each change ends the person's open shifts, so an old role never lives on in a session.
/// A password is made here, shown once and stored as a hash; it appears in no audit row and no log.
/// </summary>
internal static partial class SetupEndpoints
{
    private static readonly string[] SiteRoles = ["DEO", "Nurse", "Doctor", "HospitalManager", HospitalAdmin];
    private const string HospitalAdmin = "Admin";
    private static readonly string[] CentralRoles = ["PI", "Coordinator", "ClinicalArchitect", "Biostatistician", "Analyst", "FieldCoordinator", "Admin"];
    private static readonly PasswordHasher<string> Hasher = Passwords.Hasher;

    private const string LockStaff = "select pg_advisory_xact_lock(hashtextextended('identity.staff', 0))";

    /// <summary>
    /// A sign-in takes this in its own transaction before it reads the password, so a change of access either comes first and
    /// is seen, or waits and then ends the new shift. Sign-ins do not wait for each other.
    /// </summary>
    internal const string LockStaffShared = "select pg_advisory_xact_lock_shared(hashtextextended('identity.staff', 0))";

    /// <param name="SiteId">Null for central roles.</param>
    internal sealed record RolesBody(string[]? Roles, Guid? SiteId);

    internal sealed record NewStaffBody(string? UserName, string? DisplayName, string[]? Roles, Guid? SiteId);

    internal sealed record ActiveBody(bool? Active);

    public static void Map(IEndpointRouteBuilder api)
    {
        // Not device-outbox commands: a repeated create hits the unique user name, and the others set a state.
        var admin = api.MapGroup("/admin").AllowWithoutIdempotencyKey().AddEndpointFilter(async (invocation, next) =>
            invocation.HttpContext.RequestServices.GetRequiredService<RequestSession>() is var session && (session.IsCentralAdmin || (session.InRole(HospitalAdmin) && !session.IsCentral))
                ? await next(invocation)
                : Forbidden());
        admin.MapGet("/setup", ReadAsync);
        admin.MapPost("/staff", CreateAsync);
        admin.MapPut("/staff/{id:guid}/roles", SetRolesAsync);
        admin.MapPost("/staff/{id:guid}/password", NewPasswordAsync);
        admin.MapPut("/staff/{id:guid}/active", SetActiveAsync);
    }

    private static async Task<IResult> ReadAsync(RequestSession session, IdentityDbContext db, AuditWriter audit, TimeProvider time, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var site = session.IsCentralAdmin ? null : session.SiteId;
        var roles = (await db.StaffRoles.AsNoTracking().Where(r => r.ValidFrom <= now && (r.ValidTo == null || r.ValidTo > now) && (site == null || r.SiteId == site))
            .OrderBy(r => r.Role).Select(r => new { r.StaffId, r.Role, r.SiteId }).ToListAsync(cancel)).ToLookup(r => r.StaffId);
        var lastShift = await db.DeviceSessions.AsNoTracking().GroupBy(s => s.StaffId)
            .Select(g => new { g.Key, At = g.Max(s => s.ShiftStartedAt) }).ToDictionaryAsync(g => g.Key, g => g.At, cancel);
        var own = roles.Select(r => r.Key).ToList();
        var staff = await db.Staff.AsNoTracking().Where(s => site == null || own.Contains(s.Id)).OrderBy(s => s.DisplayName)
            .Select(s => new { s.Id, s.UserName, s.DisplayName, s.IsActive, HasPassword = s.PasswordHash != null, HasTotp = s.TotpSecret != null }).ToListAsync(cancel);
        var devices = await db.Devices.AsNoTracking().Where(d => site == null || d.SiteId == site).OrderBy(d => d.Label)
            .Select(d => new { d.Id, d.SiteId, d.Kind, d.Label, d.EnrolledAt, d.LastSeenAt, d.RevokedAt, d.CareAreas }).ToListAsync(cancel);
        // Asked of the database, because a hospital's scope hides the roles that a person holds elsewhere (ADR 0049).
        var onlyHere = site is null ? [] : (await db.Database.SqlQuery<Guid>($"select id as \"Value\" from identity.staff where identity.only_at(id, {site})").ToListAsync(cancel)).ToHashSet();
        await audit.WriteAsync([new AuditEntry("record.view", "identity.setup", null, null, null, null)], cancel);
        return TypedResults.Ok(new
        {
            staff = staff.Select(s => new
            {
                s.Id,
                s.UserName,
                s.DisplayName,
                s.IsActive,
                s.HasPassword,
                s.HasTotp,
                roles = roles[s.Id].Select(r => r.Role),
                siteId = roles[s.Id].Select(r => r.SiteId).FirstOrDefault(),
                lastShiftAt = lastShift.TryGetValue(s.Id, out var at) ? at : (DateTimeOffset?)null,
                self = s.Id == session.StaffId,
                canChange = s.Id != session.StaffId && (site is null || onlyHere.Contains(s.Id)),
            }),
            devices,
        });
    }

    private static async Task<IResult> CreateAsync(
        NewStaffBody body, RequestSession session, RequestActor actor, SystemWork work, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        var (userName, displayName) = (body.UserName?.Trim().ToLowerInvariant(), body.DisplayName?.Trim());
        if (userName is not { Length: >= 3 and <= 40 } || !UserNamePattern().IsMatch(userName) || displayName is not { Length: >= 2 and <= 80 })
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_staff",
                "A user name has 3 to 40 small letters, digits, dots or dashes; a name has 2 to 80 characters");
        }

        if (Refuse(session, body.Roles, body.SiteId) is { } refusal)
        {
            return refusal;
        }

        var id = ids.NewId();
        var password = NewPassword();
        try
        {
            return await ChangeAsync(work, session, actor, time, id, "staff.created", RoleFacts(body.Roles!, body.SiteId), async (t, now) =>
            {
                await using var insert = t.CreateCommand(
                    "insert into identity.staff (id, user_name, display_name, is_active, password_hash) values ($1, $2, $3, true, $4)",
                    id, userName, displayName, Hasher.HashPassword(userName, password));
                await insert.ExecuteNonQueryAsync(cancel);
                await AddRolesAsync(t, ids, id, body.Roles!, body.SiteId, now, cancel);
                return null;
            }, () => TypedResults.Created($"/api/v1/admin/staff/{id}", new { id, password }), cancel, body.SiteId, isNew: true);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "user_name_taken", "This user name is taken");
        }
    }

    /// <summary>Replaces all roles. The old rows stay with an end time, so who held which role when is never lost.</summary>
    private static async Task<IResult> SetRolesAsync(
        Guid id, RolesBody body, RequestSession session, RequestActor actor, SystemWork work, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        if (Refuse(session, body.Roles, body.SiteId) is { } refusal)
        {
            return refusal;
        }

        return await ChangeAsync(work, session, actor, time, id, "staff.roles_changed", RoleFacts(body.Roles!, body.SiteId), async (t, now) =>
        {
            await using var known = t.CreateCommand("select 1 from identity.staff where id = $1", id);
            if (await known.ExecuteScalarAsync(cancel) is null)
            {
                return NotFound();
            }

            // A role that would start later ends before it starts.
            await using var end = t.CreateCommand(
                "update identity.staff_role set valid_to = greatest(valid_from, $2) where staff_id = $1 and (valid_to is null or valid_to > $2)", id, now);
            await end.ExecuteNonQueryAsync(cancel);
            await AddRolesAsync(t, ids, id, body.Roles!, body.SiteId, now, cancel);
            return null;
        }, TypedResults.NoContent, cancel, body.SiteId);
    }

    private static async Task<IResult> NewPasswordAsync(Guid id, RequestSession session, RequestActor actor, SystemWork work, TimeProvider time, CancellationToken cancel)
    {
        var password = NewPassword();
        return await ChangeAsync(work, session, actor, time, id, "staff.password_reset", null, async (t, _) =>
        {
            await using var name = t.CreateCommand("select user_name from identity.staff where id = $1", id);
            if (await name.ExecuteScalarAsync(cancel) is not string userName)
            {
                return NotFound();
            }

            await using var update = t.CreateCommand("update identity.staff set password_hash = $2 where id = $1", id, Hasher.HashPassword(userName, password));
            return await update.ExecuteNonQueryAsync(cancel) == 1 ? null : NotFound();
        }, () => TypedResults.Ok(new { password }), cancel);
    }

    private static async Task<IResult> SetActiveAsync(
        Guid id, ActiveBody body, RequestSession session, RequestActor actor, SystemWork work, TimeProvider time, CancellationToken cancel)
    {
        if (body.Active is not { } active)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "active is true or false");
        }

        return await ChangeAsync(work, session, actor, time, id, active ? "staff.unblocked" : "staff.blocked", null, async (t, _) =>
        {
            await using var update = t.CreateCommand("update identity.staff set is_active = $2 where id = $1", id, active);
            return await update.ExecuteNonQueryAsync(cancel) == 1 ? null : NotFound();
        }, TypedResults.NoContent, cancel);
    }

    /// <summary>
    /// One change to another person: runs it as the system role, ends their open shifts and live connections, and writes the audit
    /// row. Changes run one at a time and only while the admin who asks still is one, so two admins cannot block each other out.
    /// The clock is read after the lock: a time from before the wait would miss what the change in front of it did.
    /// </summary>
    /// <param name="change">Null when done, else the refusal.</param>
    internal static async Task<IResult> ChangeAsync(
        SystemWork work, RequestSession session, RequestActor actor, TimeProvider time, Guid staffId, string action, JsonObject? after,
        Func<RequestTransaction, DateTimeOffset, Task<IResult?>> change, Func<IResult> done, CancellationToken cancel, Guid? siteId = null, bool isNew = false)
    {
        if (staffId == actor.StaffId)
        {
            return Problems.Result(StatusCodes.Status409Conflict, "not_yourself", "Another admin changes your own access");
        }

        // Null for the central admin. A hospital admin's change runs in the scope of that hospital, and its audit row names it.
        var site = session.IsCentralAdmin ? null : session.SiteId;
        siteId ??= site;
        var ended = new List<Guid>();
        ILiveConnectionCloser? live = null;
        var refused = await work.RunAsync(async (sp, t) =>
        {
            live = sp.GetRequiredService<ILiveConnectionCloser>();
            await using (var turn = t.CreateCommand(LockStaff))
            {
                await turn.ExecuteNonQueryAsync(cancel);
            }

            var now = time.GetUtcNow();
            await using (var still = t.CreateCommand("""
                select 1 from identity.staff s join identity.staff_role r on r.staff_id = s.id
                 where s.id = $1 and s.is_active and r.role = 'Admin' and r.site_id is not distinct from $3 and r.valid_from <= $2 and (r.valid_to is null or r.valid_to > $2)
                """, actor.StaffId!.Value, now, new NpgsqlParameter { Value = (object?)site ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid }))
            {
                if (await still.ExecuteScalarAsync(cancel) is null)
                {
                    return Forbidden();
                }
            }

            if (site is not null && !isNew && await NotTheirsAsync(t, staffId, site.Value, now, cancel) is { } notTheirs)
            {
                return notTheirs;
            }

            if (await change(t, now) is { } refusal)
            {
                return refusal;
            }

            await using (var end = t.CreateCommand("update identity.device_session set ended_at = $2 where staff_id = $1 and ended_at is null returning id", staffId, now))
            await using (var reader = await end.ExecuteReaderAsync(cancel))
            {
                while (await reader.ReadAsync(cancel))
                {
                    ended.Add(reader.GetGuid(0));
                }
            }

            await sp.GetRequiredService<AuditWriter>().WriteAsync([new AuditEntry(action, "identity.staff", staffId.ToString(), siteId, null, after)], cancel);
            return null;
        }, actor, cancel, DeviceEndpoints.Reach(session));
        ended.ForEach(id => live!.CloseSession(id));
        return refused ?? done();
    }

    /// <summary>Somebody of another hospital reads as unknown. An admin, and a person who also works elsewhere, belong to the central admin.</summary>
    private static async Task<IResult?> NotTheirsAsync(RequestTransaction t, Guid staffId, Guid site, DateTimeOffset now, CancellationToken cancel)
    {
        await using var here = t.CreateCommand("""
            select identity.only_at($1, $2) from identity.staff_role
             where staff_id = $1 and site_id = $2 and valid_from <= $3 and (valid_to is null or valid_to > $3) limit 1
            """, staffId, site, now);
        return await here.ExecuteScalarAsync(cancel) switch
        {
            null => NotFound(),
            true => null,
            _ => CentralOnly(),
        };
    }

    private static async Task AddRolesAsync(RequestTransaction t, IIdGenerator ids, Guid staffId, string[] roles, Guid? siteId, DateTimeOffset now, CancellationToken cancel)
    {
        foreach (var role in roles)
        {
            await using var insert = t.CreateCommand(
                "insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values ($1, $2, $3, $4, $5)", ids.NewId(), staffId, role, siteId, now);
            await insert.ExecuteNonQueryAsync(cancel);
        }
    }

    private static IResult? Refuse(RequestSession session, string[]? roles, Guid? siteId) =>
        !session.IsCentralAdmin && siteId != session.SiteId ? DeviceEndpoints.OtherSite()
        : !Fit(roles, siteId) ? InvalidRoles()
        : !session.IsCentralAdmin && roles!.Contains(HospitalAdmin) ? CentralOnly()
        : null;

    /// <summary>Site roles need a site and central roles have none; a person never holds both kinds. Who manages access has no other role.</summary>
    private static bool Fit(string[]? roles, Guid? siteId) =>
        roles is { Length: > 0 } && roles.Distinct().Count() == roles.Length && roles.All((siteId is null ? CentralRoles : SiteRoles).Contains)
        && (siteId is null || roles.Length == 1 || !roles.Contains(HospitalAdmin));

    private static JsonObject RoleFacts(string[] roles, Guid? siteId) =>
        new() { ["roles"] = new JsonArray([.. roles.Select(r => JsonValue.Create(r))]), ["siteId"] = siteId?.ToString() };

    /// <summary>16 characters without look-alikes (about 78 random bits), in groups that are easy to read out.</summary>
    private static string NewPassword() => string.Join('-', Enumerable.Range(0, 4)
        .Select(_ => System.Security.Cryptography.RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 4)));

    private static IResult InvalidRoles() => Problems.Result(StatusCodes.Status400BadRequest, "invalid_roles", "Pick hospital roles with a hospital, or central roles without one; a hospital admin has no second role");

    private static IResult Forbidden() => Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Setup is for admins");

    private static IResult CentralOnly() => Problems.Result(StatusCodes.Status403Forbidden, "central_only", "The central admin manages admins and people who work at more than one hospital");

    private static IResult NotFound() => Problems.Result(StatusCodes.Status404NotFound, "not_found", "No staff member with this id");

    [GeneratedRegex("^[a-z0-9]+([.-][a-z0-9]+)*$")]
    private static partial Regex UserNamePattern();
}
