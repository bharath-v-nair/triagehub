using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Identity.Internal;

internal sealed record EnrolRequest(string? Code);

internal sealed record NewCodeRequest(Guid SiteId, string? Kind, string? Label, string[]? CareAreas);

internal sealed record CareAreasRequest(string[]? CareAreas);

internal sealed record StartPairingRequest(string? Kind);

/// <summary><c>Kind</c> is what the admin believes they are pairing; it must match the screen's own kind (a wall board is never paired as the waiting-room display).</summary>
internal sealed record BindPairingRequest(string? Code, Guid SiteId, string? Kind, string? Label);

/// <summary>
/// Device enrolment with a one-time code, display pairing, and the admin's TOTP enrolment (ADR 0009). They run before any
/// site scope exists or write rows the app role may not (staff, codes), so each is one short system-role transaction
/// (<see cref="SystemWork"/>). Codes and credentials are stored only as hashes and appear nowhere in audit rows or logs.
/// </summary>
internal static class DeviceEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/devices/enrol", EnrolAsync).WithoutSession().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapPost("/display/pairing", StartPairingAsync).WithoutSession().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapGet("/display/pairing/{id:guid}", PollPairingAsync).WithoutSession();

        var admin = api.MapGroup("/admin").AllowWithoutIdempotencyKey().AddEndpointFilter(async (invocation, next) =>
            invocation.HttpContext.RequestServices.GetRequiredService<RequestSession>().InRole("Admin")
                ? await next(invocation)
                : Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Admins only"));
        admin.MapPost("/enrolment-codes", NewCodeAsync);
        admin.MapPost("/display-pairings", BindPairingAsync);
        admin.MapPost("/staff/{id:guid}/totp", EnrolTotpAsync);
        admin.MapPost("/devices/{id:guid}/revoke", RevokeAsync);
        admin.MapPut("/devices/{id:guid}/care-areas", SetCareAreasAsync);
    }

    /// <summary>
    /// Changes a device's care-area setting (ADR 0020 §2), for a device of the admin's site (any site for a central Admin); it takes
    /// effect at the device's next sign-in, where the list filter resets to it. Another site's device reads as not found.
    /// </summary>
    private static async Task<IResult> SetCareAreasAsync(Guid id, CareAreasRequest body, RequestSession session, RequestActor actor, SystemWork work, CancellationToken cancel)
    {
        var outcome = await work.RunAsync(async (sp, t) =>
        {
            await using var find = t.CreateCommand(
                "select kind, site_id from identity.device where id = $1 and revoked_at is null and ($2 or site_id = $3) for update", id, session.IsCentralAdmin, session.SiteId!.Value);
            await using (var reader = await find.ExecuteReaderAsync(cancel))
            {
                if (!await reader.ReadAsync(cancel))
                {
                    return StatusCodes.Status404NotFound;
                }

                if (!CareAreas.ValidFor(reader.GetString(0), body.CareAreas))
                {
                    return StatusCodes.Status400BadRequest;
                }
            }

            await using var update = t.CreateCommand("update identity.device set care_areas = $2 where id = $1 returning site_id", id, body.CareAreas!);
            var site = (Guid)(await update.ExecuteScalarAsync(cancel))!;
            await sp.GetRequiredService<AuditWriter>().WriteAsync(
                [new AuditEntry("device.care_areas_changed", "identity.device", id.ToString(), site, null, new JsonObject { ["careAreas"] = new JsonArray([.. body.CareAreas!.Select(a => JsonValue.Create(a))]) })], cancel);
            return StatusCodes.Status204NoContent;
        }, actor, cancel, Reach(session));
        return outcome switch
        {
            StatusCodes.Status404NotFound => Problems.Result(outcome, "not_found", "No such device at this site"),
            StatusCodes.Status400BadRequest => Problems.Result(outcome, "invalid_care_areas", "A tablet has one care area; a workstation one or more, or all; other devices none"),
            _ => TypedResults.NoContent(),
        };
    }

    /// <summary>
    /// Revokes a device of the admin's site (any site only for an Admin role held centrally): its credential stops working, its shift sessions
    /// end, and its open hub connections close at once (ADR 0009, review S5). Another site's device reads as not found.
    /// </summary>
    private static async Task<IResult> RevokeAsync(
        Guid id, RequestSession session, RequestActor actor, SystemWork work, TimeProvider time, ILiveConnectionCloser live, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var siteId = await work.RunAsync(async (sp, t) =>
        {
            await using var revoke = t.CreateCommand(
                "update identity.device set revoked_at = coalesce(revoked_at, $2) where id = $1 and ($3 or site_id = $4) returning site_id",
                id, now, session.IsCentralAdmin, session.SiteId!.Value);
            if (await revoke.ExecuteScalarAsync(cancel) is not Guid site)
            {
                return (Guid?)null;
            }

            await using var end = t.CreateCommand("update identity.device_session set ended_at = $2 where device_id = $1 and ended_at is null", id, now);
            await end.ExecuteNonQueryAsync(cancel);
            await sp.GetRequiredService<AuditWriter>().WriteAsync([new AuditEntry("device.revoked", "identity.device", id.ToString(), site, null, null)], cancel);
            return site;
        }, actor, cancel, Reach(session));
        if (siteId is null)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "not_found", "No such device at this site");
        }

        live.CloseDevice(id);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> NewCodeAsync(
        NewCodeRequest body, RequestSession session, RequestActor actor, SystemWork work, SessionRules rules, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        if (!session.IsCentralAdmin && body.SiteId != session.SiteId)
        {
            return OtherSite();
        }

        if (body.Kind is null || !DeviceKinds.All.Contains(body.Kind) || body.SiteId == Guid.Empty)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "A site and a device kind are required");
        }

        if (body.CareAreas is not null && !CareAreas.ValidFor(body.Kind, body.CareAreas))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_care_areas", "A tablet has one care area; a workstation one or more, or all; other devices none");
        }

        var now = time.GetUtcNow();
        var code = Secrets.NewCode(10);
        var id = ids.NewId();
        await work.RunAsync(async (sp, t) =>
        {
            await using var insert = t.CreateCommand(
                "insert into identity.device_enrolment (id, site_id, kind, label, code_hash, expires_at, created_by, care_areas) values ($1, $2, $3, $4, $5, $6, $7, $8)",
                id, body.SiteId, body.Kind, body.Label, Secrets.Hash(code), now + rules.CodeLifetime, actor.StaffId, body.CareAreas);
            await insert.ExecuteNonQueryAsync(cancel);
            await sp.GetRequiredService<AuditWriter>().WriteAsync(
                [new AuditEntry("device.enrolment_code_created", "identity.device_enrolment", id.ToString(), body.SiteId, null, new JsonObject { ["kind"] = body.Kind })], cancel);
            return 0;
        }, actor, cancel, Reach(session));
        return TypedResults.Created($"/api/v1/admin/enrolment-codes/{id}", new { code, expiresAt = now + rules.CodeLifetime });
    }

    private static async Task<IResult> EnrolAsync(EnrolRequest body, SystemWork work, TimeProvider time, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(body.Code))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "code_invalid", "Code not accepted");
        }

        var enrolled = await RedeemCodeAsync(body.Code, work, time, ids, cancel);
        return enrolled is null ? Problems.Result(StatusCodes.Status400BadRequest, "code_invalid", "Code not accepted") : Enrolled(http, enrolled, StatusCodes.Status201Created);
    }

    /// <summary>Redeems a one-time enrolment code (not a display pairing) and makes its device; null when the code is not accepted.</summary>
    internal static Task<EnrolledDevice?> RedeemCodeAsync(string code, SystemWork work, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        return work.RunAsync((sp, t) => RedeemAsync(sp, t, "secret_hash is null and code_hash = $2", Secrets.Hash(code), now, null, ids, cancel), null, cancel);
    }

    /// <summary>A screen waiting to be paired shows this code; <c>kind</c> is <c>display</c> (the default) or <c>wall_board</c>.</summary>
    private static async Task<IResult> StartPairingAsync(StartPairingRequest? body, SystemWork work, SessionRules rules, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        var kind = body?.Kind ?? DeviceKinds.Display;
        if (!DeviceKinds.IsScreen(kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "kind is display or wall_board");
        }

        var now = time.GetUtcNow();
        var id = ids.NewId();
        var secret = Secrets.NewToken();
        var code = await work.RunAsync(async (_, t) =>
        {
            // Six digits are easy to type, so a code still pending for another display is never reused.
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var candidate = Secrets.NewCode(6);
                await using var taken = t.CreateCommand(
                    "select 1 from identity.device_enrolment where code_hash = $1 and used_at is null and expires_at > $2", Secrets.Hash(candidate), now);
                if (await taken.ExecuteScalarAsync(cancel) is not null)
                {
                    continue;
                }

                await using var insert = t.CreateCommand(
                    "insert into identity.device_enrolment (id, kind, code_hash, secret_hash, expires_at) values ($1, $5, $2, $3, $4)",
                    id, Secrets.Hash(candidate), Secrets.Hash(secret), now + rules.CodeLifetime, kind);
                await insert.ExecuteNonQueryAsync(cancel);
                return candidate;
            }

            return null;
        }, null, cancel);
        return code is null
            ? Problems.Result(StatusCodes.Status503ServiceUnavailable, "try_again", "Try again")
            : TypedResults.Created($"/api/v1/display/pairing/{id}", new { pairingId = id, code, pollSecret = secret, expiresAt = now + rules.CodeLifetime });
    }

    private static async Task<IResult> BindPairingAsync(
        BindPairingRequest body, RequestSession session, RequestActor actor, SystemWork work, WrongCodes wrong, TimeProvider time, CancellationToken cancel)
    {
        if (!session.IsCentralAdmin && body.SiteId != session.SiteId)
        {
            return OtherSite();
        }

        if (string.IsNullOrWhiteSpace(body.Code) || body.SiteId == Guid.Empty)
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "code_invalid", "Code not accepted");
        }

        if (body.Kind is null || !DeviceKinds.IsScreen(body.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "kind is display or wall_board");
        }

        if (!wrong.TryStart(session.StaffId!.Value))
        {
            return Problems.Result(StatusCodes.Status429TooManyRequests, "too_many_codes", "Too many wrong codes. Wait 15 minutes, then type the code that the screen shows.");
        }

        var now = time.GetUtcNow();
        var bound = await work.RunAsync(async (sp, t) =>
        {
            await using var update = t.CreateCommand("""
                update identity.device_enrolment set site_id = $1, label = $2
                 where code_hash = $3 and secret_hash is not null and site_id is null and used_at is null and expires_at > $4 and kind = $5
                 returning id
                """, body.SiteId, body.Label, Secrets.Hash(body.Code), now, body.Kind);
            if (await update.ExecuteScalarAsync(cancel) is not Guid id)
            {
                // The code is real but the screen is another kind: say so, so the admin checks which TV they are standing at.
                await using var other = t.CreateCommand("""
                    select 1 from identity.device_enrolment
                     where code_hash = $1 and secret_hash is not null and site_id is null and used_at is null and expires_at > $2 and kind <> $3
                    """, Secrets.Hash(body.Code), now, body.Kind);
                return await other.ExecuteScalarAsync(cancel) is null ? "code_invalid" : "kind_mismatch";
            }

            await sp.GetRequiredService<AuditWriter>().WriteAsync(
                [new AuditEntry("device.pairing_bound", "identity.device_enrolment", id.ToString(), body.SiteId, null, new JsonObject { ["kind"] = body.Kind })], cancel);
            return null;
        }, actor, cancel, Reach(session));
        if (bound is null)
        {
            wrong.Right(session.StaffId!.Value);
        }

        return bound switch
        {
            null => TypedResults.NoContent(),
            "kind_mismatch" => Problems.Result(StatusCodes.Status400BadRequest, "kind_mismatch", "This screen is another kind; check which screen shows the code"),
            _ => Problems.Result(StatusCodes.Status400BadRequest, "code_invalid", "Code not accepted"),
        };
    }

    private static async Task<IResult> PollPairingAsync(
        Guid id, HttpContext http, SystemWork work, TimeProvider time, IIdGenerator ids, CancellationToken cancel)
    {
        var secret = http.Request.Headers["X-Pairing-Secret"].ToString();
        var now = time.GetUtcNow();
        var waiting = false;
        var enrolled = await work.RunAsync(async (sp, t) =>
        {
            await using var pending = t.CreateCommand(
                "select site_id is null from identity.device_enrolment where id = $1 and secret_hash = $2 and used_at is null and expires_at > $3", id, Secrets.Hash(secret), now);
            if (await pending.ExecuteScalarAsync(cancel) is not bool notBound)
            {
                return null;
            }

            waiting = notBound;
            return notBound ? null : await RedeemAsync(sp, t, "id = $2", id, now, null, ids, cancel);
        }, null, cancel);
        return enrolled is not null ? Enrolled(http, enrolled, StatusCodes.Status200OK)
            : waiting ? TypedResults.Json(new { status = "waiting" }, statusCode: StatusCodes.Status202Accepted)
            : TypedResults.NotFound();
    }

    /// <summary>All hospitals for the central admin, else only the admin's own (ADR 0049).</summary>
    internal static SiteScope Reach(RequestSession session) => session.IsCentralAdmin ? SiteScope.System : SiteScope.Site(session.SiteId!.Value);

    internal static IResult OtherSite() => Problems.Result(StatusCodes.Status403Forbidden, "other_site", "An admin of one hospital manages that hospital only");

    internal sealed record EnrolledDevice(Guid DeviceId, Guid SiteId, string Kind, string Label, string Credential);

    /// <summary>Marks a matching unused, unexpired, site-bound enrolment as used and makes its device; null when none matches.</summary>
    private static async Task<EnrolledDevice?> RedeemAsync(
        IServiceProvider sp, RequestTransaction t, string where, object key, DateTimeOffset now, object? unused, IIdGenerator ids, CancellationToken cancel)
    {
        (Guid Id, Guid SiteId, string Kind, string? Label, string[]? CareAreas)? row = null;
        await using (var find = t.CreateCommand(
            $"select id, site_id, kind, label, care_areas from identity.device_enrolment where used_at is null and expires_at > $1 and site_id is not null and {where} for update", now, key))
        {
            await using var reader = await find.ExecuteReaderAsync(cancel);
            if (await reader.ReadAsync(cancel))
            {
                row = (reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetFieldValue<string[]>(4));
            }
        }

        if (row is not { } found)
        {
            return null;
        }

        var credential = Secrets.NewToken();
        var device = new Device
        {
            Id = ids.NewId(),
            SiteId = found.SiteId,
            Kind = found.Kind,
            Label = found.Label ?? found.Kind,
            CredentialHash = Secrets.Hash(credential),
            EnrolledAt = now,
            CareAreas = found.CareAreas
        };
        sp.GetRequiredService<RequestActor>().SetDevice(device.Id);
        var db = sp.GetRequiredService<IdentityDbContext>();
        db.Devices.Add(device);
        await db.SaveChangesAsync(cancel);
        await using var used = t.CreateCommand("update identity.device_enrolment set used_at = $1, device_id = $2 where id = $3", now, device.Id, found.Id);
        await used.ExecuteNonQueryAsync(cancel);
        await sp.GetRequiredService<AuditWriter>().WriteAsync(
            [new AuditEntry("device.enrolled", "identity.device", device.Id.ToString(), device.SiteId, null, new JsonObject { ["kind"] = device.Kind })], cancel);
        return new EnrolledDevice(device.Id, device.SiteId, device.Kind, device.Label, credential);
    }

    internal static void SetDeviceCookie(HttpContext http, EnrolledDevice device) =>
        Cookies.Set(http, SessionRules.DeviceCookie, device.Credential, httpOnly: true, maxAge: TimeSpan.FromDays(365));

    private static IResult Enrolled(HttpContext http, EnrolledDevice device, int status)
    {
        SetDeviceCookie(http, device);
        return TypedResults.Json(new { deviceId = device.DeviceId, siteId = device.SiteId, kind = device.Kind, label = device.Label }, statusCode: status);
    }

    private static async Task<IResult> EnrolTotpAsync(Guid id, RequestSession session, RequestActor actor, SystemWork work, TimeProvider time, CancellationToken cancel)
    {
        // The key opens a central account, so an admin of one site cannot make one.
        if (!session.IsCentralAdmin)
        {
            return Problems.Result(StatusCodes.Status403Forbidden, "forbidden", "Only the central admin makes authenticator keys");
        }

        var secret = Secrets.NewTotpSecret();
        var userName = "";
        return await SetupEndpoints.ChangeAsync(work, session, actor, time, id, "staff.totp_enrolled", null, async (t, now) =>
        {
            var staff = await Lookups.FindStaffByIdAsync(t, id, now, cancel);
            if (staff is null || !staff.Roles.Any(r => r.SiteId is null))
            {
                return Problems.Result(StatusCodes.Status400BadRequest, "not_central", "TOTP is for central roles");
            }

            userName = staff.UserName;
            await using var update = t.CreateCommand("update identity.staff set totp_secret = $1, totp_step = null where id = $2", secret, id);
            await update.ExecuteNonQueryAsync(cancel);
            return null;
        }, () => TypedResults.Ok(new { secret, otpauthUri = $"otpauth://totp/TriageHub:{Uri.EscapeDataString(userName)}?secret={secret}&issuer=TriageHub" }), cancel);
    }
}
