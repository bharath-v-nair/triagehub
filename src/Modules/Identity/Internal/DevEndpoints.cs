using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

internal sealed record DevDeviceRequest(string? Kind);

internal sealed record DevSignInRequest(string? Role);

/// <summary>
/// Sign-in shortcuts for the local Compose stack (README "Sign in on the local stack"). Mapped only when the host environment is
/// Development and <c>Dev:Enrolment</c> is true; in any other environment the switch is ignored and none of these routes exist
/// (ADR 0009's rule for the demo switcher; <c>DevSignInTests</c> fails the build otherwise).
/// <list type="bullet">
/// <item><c>GET /dev/enrol?code=…</c> redeems a seeded one-time code (<c>deploy/db/seed/dev-logins.sql</c>), then opens the app.</item>
/// <item><c>GET /dev</c> is the quick sign-in page: one click enrols this browser as a desk, tablet or laptop of site S01, one
/// more signs in a site role with the fixed dev PIN, so the real sign-in screens stay as they are and can still be tested. "Staff wall
/// board" pairs this browser as a wall board of S01 at once (no admin code) and opens it.</item>
/// </list>
/// </summary>
internal static class DevEndpoints
{
    public const string DevPin = "4821";

    private static readonly Guid DevSite = Guid.Parse("01930000-0000-7000-8000-000000000001");
    private static readonly string[] Kinds = ["desk", "tablet", "laptop", DeviceKinds.WallBoard];

    private static readonly Dictionary<string, string> UserNames = new()
    {
        ["DEO"] = "s01.deo",
        ["Nurse"] = "s01.nurse",
        ["Doctor"] = "s01.doctor",
        ["HospitalManager"] = "s01.manager",
        // Central: no TOTP here (Development only, like the missing password); a locked screen resumes with the dev password.
        ["Admin"] = "central.admin",
        ["Coordinator"] = "central.coordinator",
    };

    public static bool Enabled(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue("Dev:Enrolment", false);

    public static void Map(IEndpointRouteBuilder api)
    {
        // The code travels in the query string, which the web server's access log leaves out (deploy/web/nginx.conf).
        api.MapGet("/dev/enrol", EnrolAsync).WithoutSession().LimitByIp();
        api.MapGet("/dev", () => TypedResults.Content(Page, "text/html; charset=utf-8")).WithoutSession();
        api.MapPost("/dev/device", EnrolDeviceAsync).WithoutSession().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapPost("/dev/session", SignInAsync).DeviceOnly().LimitByIp().AllowWithoutIdempotencyKey();
    }

    private static async Task<IResult> EnrolAsync(string? code, SystemWork work, TimeProvider time, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        // A GET that changes state: only a typed or pasted address, never a link from another site. A typed address arrives with no
        // Sec-Fetch-Site or "none"; once the app's service worker is installed it re-fetches the navigation itself, as "same-origin".
        var fetchSite = http.Request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite is not ("" or "none" or "same-origin"))
        {
            return TypedResults.Text("Type or paste this address into the address bar; it does not work from a link.", statusCode: StatusCodes.Status400BadRequest);
        }

        var enrolled = string.IsNullOrWhiteSpace(code) ? null : await DeviceEndpoints.RedeemCodeAsync(code.Trim(), work, time, ids, cancel);
        if (enrolled is null)
        {
            return TypedResults.Text("Code not accepted: it may be mistyped or used already. Open the same address with the next code from deploy/db/seed/dev-logins.md, e.g. /api/v1/dev/enrol?code=dev-phone-2, or use /api/v1/dev.", statusCode: StatusCodes.Status400BadRequest);
        }

        DeviceEndpoints.SetDeviceCookie(http, enrolled);
        return TypedResults.Redirect("/");
    }

    /// <summary>Makes a one-time code for this browser and redeems it at once, through the same path as an admin-made code.</summary>
    private static async Task<IResult> EnrolDeviceAsync(DevDeviceRequest body, SystemWork work, TimeProvider time, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        if (body.Kind is null || !Kinds.Contains(body.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Pick desk, tablet, laptop or wall_board");
        }

        var now = time.GetUtcNow();
        var code = Secrets.NewCode(10);
        var id = ids.NewId();
        await work.RunAsync(async (sp, t) =>
        {
            await using var insert = t.CreateCommand(
                "insert into identity.device_enrolment (id, site_id, kind, label, code_hash, expires_at) values ($1, $2, $3, $4, $5, $6)",
                id, DevSite, body.Kind, $"Dev {body.Kind} (quick sign-in)", Secrets.Hash(code), now + TimeSpan.FromMinutes(1));
            await insert.ExecuteNonQueryAsync(cancel);
            await sp.GetRequiredService<AuditWriter>().WriteAsync(
                [new AuditEntry("device.enrolment_code_created", "identity.device_enrolment", id.ToString(), DevSite, null, new JsonObject { ["kind"] = body.Kind, ["dev"] = true })], cancel);
            return 0;
        }, null, cancel);

        var enrolled = await DeviceEndpoints.RedeemCodeAsync(code, work, time, ids, cancel);
        if (enrolled is null)
        {
            return Problems.Result(StatusCodes.Status500InternalServerError, "enrol_failed", "The new code was not accepted");
        }

        DeviceEndpoints.SetDeviceCookie(http, enrolled);
        return TypedResults.Created("/api/v1/session", new { deviceId = enrolled.DeviceId, siteId = enrolled.SiteId, kind = enrolled.Kind, label = enrolled.Label });
    }

    /// <summary>Starts a shift for the seeded user of that role with the fixed dev PIN, as a real sign-in with that PIN would.</summary>
    private static async Task<IResult> SignInAsync(
        DevSignInRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        var device = currentDevice.Info!;
        if (body.Role is null || !UserNames.TryGetValue(body.Role, out var userName) || DeviceKinds.IsScreen(device.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", $"Pick one of {string.Join(", ", UserNames.Keys)}");
        }

        var now = time.GetUtcNow();
        await tx.ApplyScopeAsync(SiteScope.Site(device.SiteId), cancel);
        var staff = await work.RunAsync((_, t) => Lookups.FindStaffByUserNameAsync(t, userName, now, cancel), null, cancel);
        var roles = staff is { IsActive: true } ? staff.EligibleOn(device) : [];
        if (roles.Count == 0)
        {
            return Problems.Result(StatusCodes.Status404NotFound, "no_dev_user", $"{userName} cannot sign in on this device");
        }

        var central = roles.Any(r => r.SiteId is null);
        var dto = await SessionEndpoints.StartShiftAsync(staff!, roles, device, central ? null : SessionEndpoints.HashPin(staff!.UserName, DevPin), null, db, actor, audit, ids, rules, now, http, cancel);
        return TypedResults.Created("/api/v1/session", dto);
    }

    private const string Page = $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex">
        <title>Dev sign-in</title>
        <style>
          :root { color-scheme: light dark; --bg: #f6f5f1; --card: #fff; --ink: #1c1b18; --muted: #5d5a52; --line: #d9d5ca; --accent: #0b5d4b; --warn: #8a4b00; }
          @media (prefers-color-scheme: dark) { :root { --bg: #151513; --card: #1f1e1b; --ink: #eceae4; --muted: #a8a49a; --line: #3a3833; --accent: #5cc3a6; --warn: #f0b060; } }
          * { box-sizing: border-box; }
          body { margin: 0; background: var(--bg); color: var(--ink); font: 16px/1.45 system-ui, -apple-system, "Segoe UI", sans-serif; }
          main { max-width: 34rem; margin: 0 auto; padding: 24px 16px 48px; }
          h1 { font-size: 1.4rem; margin: 0 0 4px; }
          .tag { display: inline-block; font-size: .75rem; font-weight: 600; letter-spacing: .04em; text-transform: uppercase; color: var(--warn); border: 1px solid currentColor; border-radius: 4px; padding: 1px 6px; }
          section { background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 16px; margin-top: 16px; }
          h2 { font-size: 1rem; margin: 0 0 10px; }
          p { margin: 0 0 10px; color: var(--muted); }
          .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(9rem, 1fr)); gap: 8px; }
          button { font: inherit; font-weight: 600; min-height: 48px; padding: 10px 12px; border-radius: 8px; border: 1px solid var(--accent); background: transparent; color: var(--accent); cursor: pointer; }
          button:hover, button:focus-visible { background: var(--accent); color: var(--card); }
          button:disabled { opacity: .5; cursor: wait; }
          .pin { font: 700 1.6rem/1 ui-monospace, Menlo, monospace; letter-spacing: .2em; color: var(--ink); }
          #status { min-height: 1.5em; margin-top: 16px; font-weight: 600; }
          #status.bad { color: var(--warn); }
          a { color: var(--accent); }
        </style>
        </head>
        <body>
        <main>
          <span class="tag">Local development only</span>
          <h1>Dev sign-in</h1>
          <p>Shortcuts for testing on this computer or phone. The real sign-in screens still work as usual.</p>

          <section>
            <h2>Step 1: use this browser as…</h2>
            <p>Do this once per browser (again after the database is reset).</p>
            <div class="grid">
              <button type="button" data-kind="desk">Registration desk</button>
              <button type="button" data-kind="tablet">Tablet / phone</button>
              <button type="button" data-kind="laptop">Laptop</button>
            </div>
          </section>

          <section>
            <h2>Or: a screen with no sign-in</h2>
            <p>Pairs this browser as the nurses' station TV of site S01 and opens it. Use a separate browser or a private window: it replaces this browser's device.</p>
            <div class="grid">
              <button type="button" data-kind="wall_board">Staff wall board</button>
            </div>
          </section>

          <section>
            <h2>Step 2: sign in as…</h2>
            <p>Opens the app signed in. When the screen locks, unlock with the dev PIN:</p>
            <p class="pin">{{DevPin}}</p>
            <div class="grid">
              <button type="button" data-role="DEO">DEO (desk)</button>
              <button type="button" data-role="Nurse">Nurse</button>
              <button type="button" data-role="Doctor">Doctor</button>
              <button type="button" data-role="HospitalManager">Manager</button>
              <button type="button" data-role="Admin">Admin (live ops)</button>
              <button type="button" data-role="Coordinator">Coordinator (trial overview)</button>
            </div>
            <p>Admin and Coordinator are central roles: use a <strong>Laptop</strong> browser; its lock screen asks for the password <strong>dev-only-pass</strong>.</p>
          </section>

          <div id="status" role="status" aria-live="polite"></div>
          <p><a href="/">Open the app without signing in</a></p>
        </main>
        <script>
          const status = document.getElementById('status');
          const say = (text, bad) => { status.textContent = text; status.className = bad ? 'bad' : ''; };
          const xsrf = () => (document.cookie.match(/(?:^|; )__Host-th_xsrf=([^;]*)/) || [])[1];
          async function post(path, body) {
            if (!xsrf()) await fetch('/api/v1/session', { credentials: 'same-origin' });
            const response = await fetch(path, {
              method: 'POST', credentials: 'same-origin',
              headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': xsrf() || '' },
              body: JSON.stringify(body),
            });
            const json = await response.json().catch(() => ({}));
            return { ok: response.ok, status: response.status, json };
          }
          const buttons = (disabled) => document.querySelectorAll('button').forEach(b => b.disabled = disabled);
          async function enrol(kind) {
            const r = await post('/api/v1/dev/device', { kind });
            if (r.ok && r.json.kind === 'wall_board') { say('Paired as the staff wall board. Opening it…'); location.assign('/wall'); return null; }
            say(r.ok ? 'This browser is now a ' + r.json.kind + ' of site S01. Now pick who signs in.' : 'Could not set up this browser (' + r.status + ').', !r.ok);
            return r.ok;
          }
          async function signIn(role) {
            const r = await post('/api/v1/dev/session', { role });
            if (r.ok) { say('Signed in. Opening the app…'); location.assign('/'); return true; }
            say(r.status === 401 ? 'Do step 1 first: this browser is not set up yet.' : 'Could not sign in (' + r.status + ').', true);
            return false;
          }
          document.querySelectorAll('button').forEach(button => button.addEventListener('click', async () => {
            buttons(true);
            try {
              if (button.dataset.kind) await enrol(button.dataset.kind);
              else await signIn(button.dataset.role);
            } catch {
              say('The app is not answering. Is the stack running?', true);
            } finally {
              buttons(false);
            }
          }));
          // One address per demo window (deploy/demo/open-ed.sh): #device=tablet&role=Nurse signs in, setting the browser up
          // first only when it is not a device yet; #device=wall_board pairs the TV. Same calls as the buttons.
          (async () => {
            const auto = new URLSearchParams(location.hash.slice(1));
            const kind = auto.get('device'), role = auto.get('role');
            if (!kind) return;
            buttons(true);
            try {
              if (!role) {
                // A wall board already paired keeps its pairing: opening it again does not make another device.
                if (kind === 'wall_board' && (await fetch('/api/v1/wall-board', { credentials: 'same-origin' })).ok) { location.assign('/wall'); return; }
                await enrol(kind);
                return;
              }
              const first = await post('/api/v1/dev/session', { role });
              if (first.ok) { say('Signed in. Opening the app…'); location.assign('/'); return; }
              if (await enrol(kind)) await signIn(role);
            } catch {
              say('The app is not answering. Is the stack running?', true);
            } finally {
              buttons(false);
            }
          })();
        </script>
        </body>
        </html>
        """;
}
