using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed record SignInRequest(string? UserName, string? Password, string? Totp, string? Pin, string? OfflinePublicKey);

internal sealed record ResumeRequest(Guid StaffId, string? Pin, string? Password);

internal sealed record ConfirmPinRequest(string? Pin);

internal sealed record SessionDto(
    Guid StaffId, string DisplayName, string[] Roles, Guid SiteId, string DeviceKind, int IdleHideSeconds, DateTimeOffset ShiftExpiresAt, bool Demo,
    string[] CareAreas, string TemperatureUnit, bool Central);

/// <summary>The session call's answer on a paired screen: no staff member, no roles, never idle-locked.</summary>
internal sealed record ScreenSessionDto(string[] Roles, Guid SiteId, string DeviceKind, int IdleHideSeconds, bool Demo, string[] CareAreas);

/// <summary>
/// Shift sign-in, resume, lock and sign-out (ADR 0009, ADR 0015 B5). Sign-in and resume need only the registered device;
/// every other call needs the session the sign-in made. These writes are not device outbox commands, so they need no
/// <c>Idempotency-Key</c>. Failures are generic, so they say nothing about which part was wrong.
/// </summary>
internal static partial class SessionEndpoints
{
    private static readonly PasswordHasher<string> Hasher = Passwords.Hasher;
    private static readonly string DummyHash = Hasher.HashPassword("staff", "not-a-real-password");

    /// <summary>The device PIN hash a shift keeps; shared with the Development quick sign-in.</summary>
    internal static string HashPin(string userName, string pin) => Hasher.HashPassword(userName, pin);

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex FourDigits();

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/session", Current).AllowDisplay();
        api.MapPost("/session", SignInAsync).DeviceOnly().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapPost("/session/resume", ResumeAsync).DeviceOnly().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapPost("/session/lock", LockAsync).AllowWithoutIdempotencyKey();
        api.MapPost("/session/confirm-pin", ConfirmPinAsync).LimitByIp().AllowWithoutIdempotencyKey();
        api.MapDelete("/session", SignOutAsync).AllowWithoutIdempotencyKey();
    }

    public static SessionDto ToDto(RequestSession session, SessionRules rules) => new(
        session.StaffId!.Value, session.DisplayName, [.. session.Roles], session.SiteId!.Value, session.DeviceKind!,
        rules.IdleHideSeconds(session.DeviceKind!), session.ShiftExpiresAt, rules.DemoMode, [.. session.DeviceCareAreas],
        rules.TemperatureUnit(session.SiteId!.Value), session.IsCentral);

    /// <summary>
    /// The signed-in staff member; a paired screen (waiting-room display, staff wall board) has no staff session, so it gets its
    /// device alone: the app routes a TV by its kind. A staff device with no session is still refused (the middleware).
    /// </summary>
    private static IResult Current(RequestSession session, SessionRules rules) => session.IsSignedIn
        ? TypedResults.Ok(ToDto(session, rules))
        : TypedResults.Ok(new ScreenSessionDto([], session.SiteId!.Value, session.DeviceKind!, 0, rules.DemoMode, []));

    private static async Task<IResult> SignInAsync(
        SignInRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        var device = currentDevice.Info!;
        if (DeviceKinds.IsScreen(device.Kind))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "display_device", "A display has no staff sign-in");
        }

        if (string.IsNullOrWhiteSpace(body.UserName) || string.IsNullOrEmpty(body.Password) || (body.Pin is not null && !FourDigits().IsMatch(body.Pin)))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "User name, password and a 4-digit PIN are required");
        }

        var now = time.GetUtcNow();
        await tx.ApplyScopeAsync(SiteScope.Site(device.SiteId), cancel);
        await using (var wait = tx.CreateCommand(SetupEndpoints.LockStaffShared))
        {
            await wait.ExecuteNonQueryAsync(cancel);
        }

        var staff = await work.RunAsync((_, t) => Lookups.FindStaffByUserNameAsync(t, body.UserName, now, cancel), null, cancel);
        var (failure, roles, codeStep, oldHash) = Check(staff, body, device, now);
        if (failure is null && codeStep is { } step && !await work.RunAsync((_, t) => UseCodeAsync(t, staff!, step, cancel), null, cancel))
        {
            failure = "totp_used";
        }

        if (failure is not null)
        {
            await audit.WriteAsync([new AuditEntry("session.sign_in_failed", "identity.device", device.Id.ToString(), device.SiteId, null, new JsonObject { ["reason"] = failure })], cancel);
            return Problems.Result(StatusCodes.Status401Unauthorized, "sign_in_failed", "User name, password or code not accepted");
        }

        if (oldHash)
        {
            await work.RunAsync((_, t) => RehashAsync(t, staff!, body.Password, cancel), null, cancel);
        }

        var central = roles.Any(r => r.SiteId is null);
        if (!central && body.Pin is null)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Set a 4-digit PIN for this device");
        }

        var dto = await StartShiftAsync(staff!, roles, device, central ? null : HashPin(staff!.UserName, body.Pin!), body.OfflinePublicKey, db, actor, audit, ids, rules, now, http, cancel);
        return TypedResults.Created("/api/v1/session", dto);
    }

    /// <summary>Shared by sign-in and the demo switcher: ends this staff member's open shift on the device and starts a new one.</summary>
    public static async Task<SessionDto> StartShiftAsync(
        StaffInfo staff, IReadOnlyList<RoleInfo> roles, DeviceInfo device, string? pinHash, string? offlinePublicKey,
        IdentityDbContext db, RequestActor actor, AuditWriter audit, IIdGenerator ids, SessionRules rules, DateTimeOffset now, HttpContext http, CancellationToken cancel)
    {
        var roleNames = roles.Select(r => r.Role).Distinct().ToArray();
        actor.Set(staff.Id, roleNames[0], device.Id);
        foreach (var open in await db.DeviceSessions.Where(s => s.DeviceId == device.Id && s.StaffId == staff.Id && s.EndedAt == null).ToListAsync(cancel))
        {
            open.EndedAt = now;
        }

        await db.SaveChangesAsync(cancel); // before the insert: one open shift per staff member per device

        var token = Secrets.NewToken();
        var session = new DeviceSession
        {
            Id = ids.NewId(),
            SiteId = device.SiteId,
            DeviceId = device.Id,
            StaffId = staff.Id,
            ShiftStartedAt = now,
            ExpiresAt = now + rules.Shift,
            TokenHash = Secrets.Hash(token),
            PinHash = pinHash,
            OfflinePublicKey = offlinePublicKey,
            LastActivityAt = now,
        };
        db.DeviceSessions.Add(session);
        await db.SaveChangesAsync(cancel);
        await audit.WriteAsync([new AuditEntry("session.sign_in", "identity.device_session", session.Id.ToString(), device.SiteId, null, null)], cancel);

        Cookies.Set(http, SessionRules.SessionCookie, token, httpOnly: true, maxAge: null);
        return new SessionDto(staff.Id, staff.DisplayName, roleNames, device.SiteId, device.Kind, rules.IdleHideSeconds(device.Kind), session.ExpiresAt, rules.DemoMode,
            CareAreas.Effective(device.CareAreas), rules.TemperatureUnit(device.SiteId), roles.Any(r => r.SiteId is null));
    }

    /// <summary>
    /// Spends a one-time code (ASVS 6.5.1): true for the first sign-in with this time step or a later one. The row lock of the
    /// update puts two requests of the same moment in order. In its own transaction, so a code stays spent when the rest fails.
    /// </summary>
    private static async Task<bool> UseCodeAsync(RequestTransaction t, StaffInfo staff, long step, CancellationToken cancel)
    {
        await using var use = t.CreateCommand(
            "update identity.staff set totp_step = $2 where id = $1 and totp_secret = $3 and (totp_step is null or totp_step < $2)", staff.Id, step, staff.TotpSecret!);
        return await use.ExecuteNonQueryAsync(cancel) == 1;
    }

    /// <summary>Stores the password just typed with today's rounds, unless an admin has set another one since it was read.</summary>
    private static async Task<int> RehashAsync(RequestTransaction t, StaffInfo staff, string password, CancellationToken cancel)
    {
        await using var update = t.CreateCommand(
            "update identity.staff set password_hash = $2 where id = $1 and password_hash = $3", staff.Id, Hasher.HashPassword(staff.UserName, password), staff.PasswordHash!);
        return await update.ExecuteNonQueryAsync(cancel);
    }

    private static (string? Failure, IReadOnlyList<RoleInfo> Roles, long? CodeStep, bool OldHash) Check(StaffInfo? staff, SignInRequest body, DeviceInfo device, DateTimeOffset now)
    {
        // Always spend the same hashing time, so an unknown user costs what a wrong password costs.
        var verified = Passwords.Verify(staff?.UserName ?? "staff", staff?.PasswordHash ?? DummyHash, body.Password!);
        if (staff is not { IsActive: true } || staff.PasswordHash is null || verified == PasswordVerificationResult.Failed)
        {
            return ("bad_credentials", [], null, false);
        }

        var roles = staff.EligibleOn(device);
        if (roles.Count == 0)
        {
            return ("no_role", [], null, false);
        }

        long? codeStep = null;
        if (roles.Any(r => r.SiteId is null))
        {
            if (staff.TotpSecret is null)
            {
                return ("totp_not_enrolled", [], null, false);
            }

            codeStep = Secrets.TotpStep(staff.TotpSecret, body.Totp, now);
            if (codeStep is null)
            {
                return ("bad_totp", [], null, false);
            }
        }

        return (null, roles, codeStep, verified == PasswordVerificationResult.SuccessRehashNeeded);
    }

    private static async Task<IResult> ResumeAsync(
        ResumeRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        var device = currentDevice.Info!;
        if (DeviceKinds.IsScreen(device.Kind))
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "display_device", "A display has no staff sign-in");
        }

        if ((body.Pin is null) == (body.Password is null) || (body.Pin is not null && !FourDigits().IsMatch(body.Pin)))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Send a 4-digit PIN, or the password on a central laptop");
        }

        var now = time.GetUtcNow();
        await tx.ApplyScopeAsync(SiteScope.Site(device.SiteId), cancel);
        var staff = await work.RunAsync((_, t) => Lookups.FindStaffByIdAsync(t, body.StaffId, now, cancel), null, cancel);
        var roles = staff?.EligibleOn(device) ?? [];
        var session = staff is { IsActive: true } && roles.Count > 0
            // FOR UPDATE: parallel guesses queue on the row, so each wrong PIN is counted and the fifth blocks the rest.
            ? await db.DeviceSessions.FromSql($"select * from identity.device_session where device_id = {device.Id} and staff_id = {staff.Id} and ended_at is null for update")
                .SingleOrDefaultAsync(cancel)
            : null;
        if (session is null || now >= session.ExpiresAt)
        {
            // Not a PIN check: this person has no open shift on this device (e.g. another sign-in replaced the device cookie).
            return Problems.Result(StatusCodes.Status401Unauthorized, "no_shift", "No open shift on this device: sign in with your password");
        }

        actor.Set(staff!.Id, roles[0].Role, device.Id);
        if (session.PinBlockedAt is not null)
        {
            return Problems.Result(StatusCodes.Status423Locked, "pin_blocked", "Too many wrong PINs: sign in with your password");
        }

        var central = roles.Any(r => r.SiteId is null);
        if (central == (body.Pin is not null))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", central ? "A central laptop resumes with the password" : "Resume with the 4-digit PIN");
        }

        // A demo session has no PIN; outside demo mode a session without one cannot be resumed.
        var accepted = central
            ? staff.PasswordHash is not null && Hasher.VerifyHashedPassword(staff.UserName, staff.PasswordHash, body.Password!) != PasswordVerificationResult.Failed
            : session.PinHash is null ? rules.DemoMode : Hasher.VerifyHashedPassword(staff.UserName, session.PinHash, body.Pin!) != PasswordVerificationResult.Failed;
        if (!accepted)
        {
            session.PinFailures++;
            session.PinBlockedAt = session.PinFailures >= SessionRules.PinAttempts ? now : null;
            await db.SaveChangesAsync(cancel);
            await audit.WriteAsync([new AuditEntry("session.pin_failed", "identity.device_session", session.Id.ToString(), device.SiteId, null, null)], cancel);
            return session.PinBlockedAt is null
                ? Problems.Result(StatusCodes.Status401Unauthorized, "resume_failed", "PIN or password not accepted")
                : Problems.Result(StatusCodes.Status423Locked, "pin_blocked", "Too many wrong PINs: sign in with your password");
        }

        var token = Secrets.NewToken();
        session.TokenHash = Secrets.Hash(token); // a new cookie at each resume; the old one stops working
        (session.ToolTokenHash, session.ToolTokenExpiresAt, session.ToolNames) = (null, null, null); // a stopped tool token never comes back
        session.PinFailures = 0;
        session.LastActivityAt = now;
        await db.SaveChangesAsync(cancel);
        await audit.WriteAsync([new AuditEntry("session.resume", "identity.device_session", session.Id.ToString(), device.SiteId, null, null)], cancel);
        Cookies.Set(http, SessionRules.SessionCookie, token, httpOnly: true, maxAge: null);
        return TypedResults.Ok(new SessionDto(staff.Id, staff.DisplayName, [.. roles.Select(r => r.Role).Distinct()], device.SiteId, device.Kind, rules.IdleHideSeconds(device.Kind), session.ExpiresAt, rules.DemoMode,
            CareAreas.Effective(device.CareAreas), rules.TemperatureUnit(device.SiteId), roles.Any(r => r.SiteId is null)));
    }

    /// <summary>
    /// The step-up (ADR 0027 §2): the signed-in person re-enters their own shift PIN before a decision that cannot be undone. A right
    /// PIN leaves a one-use confirmation on this session (<see cref="IPinConfirmations"/>); a wrong one counts with the resume
    /// failures, so five wrong PINs, here or at resume, block the PIN until a password sign-in. 403, not 401, so the app does not lock.
    /// </summary>
    private static async Task<IResult> ConfirmPinAsync(
        ConfirmPinRequest body, RequestSession current, SystemWork work, SessionRules rules, TimeProvider time, IdentityDbContext db, AuditWriter audit,
        CancellationToken cancel)
    {
        if (body.Pin is null || !FourDigits().IsMatch(body.Pin))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Send your 4-digit PIN");
        }

        var now = time.GetUtcNow();
        var session = current.SessionId is { } id && !current.IsCentral
            ? await db.DeviceSessions.FromSql($"select * from identity.device_session where id = {id} and ended_at is null for update").SingleOrDefaultAsync(cancel)
            : null;
        if (session is null)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "pin_rejected", "Only staff signed in with a PIN on this device confirm it");
        }

        if (session.PinBlockedAt is not null)
        {
            return Problems.Result(StatusCodes.Status423Locked, "pin_blocked", "Too many wrong PINs: sign in with your password");
        }

        var staff = await work.RunAsync((_, t) => Lookups.FindStaffByIdAsync(t, session.StaffId, now, cancel), null, cancel);
        // As resume: a demo session has no PIN; outside demo mode a session without one cannot confirm.
        var accepted = session.PinHash is null
            ? rules.DemoMode
            : staff is not null && Hasher.VerifyHashedPassword(staff.UserName, session.PinHash, body.Pin) != PasswordVerificationResult.Failed;
        if (!accepted)
        {
            session.PinFailures++;
            session.PinBlockedAt = session.PinFailures >= SessionRules.PinAttempts ? now : null;
            session.PinConfirmedAt = null;
            await db.SaveChangesAsync(cancel);
            await audit.WriteAsync([new AuditEntry("session.pin_failed", "identity.device_session", session.Id.ToString(), session.SiteId, null, null)], cancel);
            return session.PinBlockedAt is null
                ? Problems.Result(StatusCodes.Status403Forbidden, "pin_rejected", "PIN not accepted")
                : Problems.Result(StatusCodes.Status423Locked, "pin_blocked", "Too many wrong PINs: sign in with your password");
        }

        (session.PinFailures, session.PinConfirmedAt) = (0, now);
        await db.SaveChangesAsync(cancel);
        await audit.WriteAsync([new AuditEntry("session.pin_confirmed", "identity.device_session", session.Id.ToString(), session.SiteId, null, null)], cancel);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> LockAsync(RequestSession session, RequestTransaction transaction, AuditWriter audit, CancellationToken cancel)
    {
        await using (var stop = transaction.CreateCommand("""
            update identity.device_session set tool_token_hash = null, tool_token_expires_at = null, tool_names = null
             where id = $1 and tool_token_hash is not null
            """, session.SessionId!.Value))
        {
            await stop.ExecuteNonQueryAsync(cancel); // a locked screen: nobody is there, so no client reads for them
        }

        await audit.WriteAsync([new AuditEntry("session.lock", "identity.device_session", session.SessionId.ToString(), session.SiteId, null, null)], cancel);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> SignOutAsync(
        RequestSession session, RequestActor actor, SystemWork work, AuditWriter audit, TimeProvider time, HttpContext http, ILiveConnectionCloser live, CancellationToken cancel)
    {
        // The app role reads every site's rows for a central user but may not write them, so ending the shift is a system step.
        var now = time.GetUtcNow();
        await work.RunAsync(async (_, t) =>
        {
            await using var end = t.CreateCommand("update identity.device_session set ended_at = $1 where id = $2 and ended_at is null", now, session.SessionId!.Value);
            return await end.ExecuteNonQueryAsync(cancel);
        }, null, cancel);
        live.CloseSession(session.SessionId!.Value); // the session row is already ended: no open hub connection keeps pushing (S5)
        await audit.WriteAsync([new AuditEntry("session.sign_out", "identity.device_session", session.SessionId.ToString(), session.SiteId, null, null)], cancel);
        http.Response.Cookies.Delete(SessionRules.SessionCookie, new CookieOptions { Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });
        return TypedResults.NoContent();
    }
}

internal static class Cookies
{
    public static void Set(HttpContext http, string name, string value, bool httpOnly, TimeSpan? maxAge) =>
        http.Response.Cookies.Append(name, value, new CookieOptions { HttpOnly = httpOnly, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = maxAge });
}
