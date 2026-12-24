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
/// <item><c>GET /dev</c> is the demo start page: one button per screen makes this browser the right device of site S01 (only
/// when it is not one already), signs in that screen's role with the fixed dev PIN and opens it; the two TVs (staff wall board,
/// waiting-room display) are paired at once, each as its own kind. Below, the step-by-step buttons for the other roles. The
/// real sign-in screens stay as they are and can still be tested (<c>/signin?manual=1</c>).</item>
/// <item><c>GET /dev/info</c> tells the app the start page (a signed-out visitor lands there) and the PIN its lock screen shows.</item>
/// </list>
/// </summary>
internal static class DevEndpoints
{
    public const string DevPin = "4821";
    private const string StartPage = "/api/v1/dev";

    private static readonly Guid DevSite = Guid.Parse("01930000-0000-7000-8000-000000000001");
    private static readonly string[] Kinds = ["desk", "tablet", "laptop", DeviceKinds.WallBoard, DeviceKinds.Display];

    private static readonly Dictionary<string, string> UserNames = new()
    {
        ["DEO"] = "s01.deo",
        ["Nurse"] = "s01.nurse",
        ["Doctor"] = "s01.doctor",
        ["HospitalManager"] = "s01.manager",
        // Central: no TOTP here (Development only, like the missing password); a locked screen resumes with the dev password.
        ["Admin"] = "central.admin",
        ["Coordinator"] = "central.coordinator",
        ["Analyst"] = "central.analyst",
        ["Biostatistician"] = "central.biostatistician",
        ["PI"] = "central.pi",
        ["ClinicalArchitect"] = "central.architect",
    };

    public static bool Enabled(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue("Dev:Enrolment", false);

    public static void Map(IEndpointRouteBuilder api)
    {
        // The code travels in the query string, which the web server's access log leaves out (deploy/web/nginx.conf).
        api.MapGet("/dev/enrol", EnrolAsync).WithoutSession().LimitByIp();
        api.MapGet("/dev", () => TypedResults.Content(Page, "text/html; charset=utf-8")).WithoutSession();
        api.MapGet("/dev/info", () => TypedResults.Ok(new { pin = DevPin, startPage = StartPage })).WithoutSession();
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
    internal static async Task<IResult> EnrolDeviceAsync(DevDeviceRequest body, SystemWork work, TimeProvider time, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        if (body.Kind is null || !Kinds.Contains(body.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", "Pick desk, tablet, laptop, wall_board or display");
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
    private static Task<IResult> SignInAsync(
        DevSignInRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel) =>
        SignInCoreAsync(body, UserNames.Keys, currentDevice, tx, actor, work, rules, time, db, audit, ids, http, cancel);

    // Everyone knows this PIN, so one hash per process is enough, and a visitor of the small demo server does not wait for it.
    private static readonly Lazy<string> DevPinHash = new(() => SessionEndpoints.HashPin("dev", DevPin));

    /// <summary>The sign-in both the dev page and the hosted demo page use; <paramref name="allowedRoles"/> is what the caller's page offers.</summary>
    internal static async Task<IResult> SignInCoreAsync(
        DevSignInRequest body, IReadOnlyCollection<string> allowedRoles, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel)
    {
        var device = currentDevice.Info!;
        if (body.Role is null || !allowedRoles.Contains(body.Role) || !UserNames.TryGetValue(body.Role, out var userName) || DeviceKinds.IsScreen(device.Kind))
        {
            return Problems.Result(StatusCodes.Status400BadRequest, "invalid_request", $"Pick one of {string.Join(", ", allowedRoles)}");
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
        var dto = await SessionEndpoints.StartShiftAsync(staff!, roles, device, central ? null : DevPinHash.Value, null, db, actor, audit, ids, rules, now, http, cancel);
        return TypedResults.Created("/api/v1/session", dto);
    }

    private const string Page = $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex">
        <title>Demo start · TriageHub</title>
        <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
        <link rel="stylesheet" href="https://fonts.googleapis.com/css2?family=IBM+Plex+Mono:wght@600;700&family=IBM+Plex+Sans:wght@400;600&display=swap">
        <style>
          :root { color-scheme: light dark; --bg: #f5f3ee; --card: #fff; --ink: #1e293b; --muted: #556070; --line: #a8a090; --accent: #155e75; --on-accent: #fff; --warn: #8a4b00; --code: #ece8df; }
          @media (prefers-color-scheme: dark) { :root { --bg: #11161b; --card: #1a2128; --ink: #e6e9ee; --muted: #a2acb9; --line: #4a5561; --accent: #7fb8d6; --on-accent: #0c1a22; --warn: #f0b060; --code: #232c35; } }
          * { box-sizing: border-box; }
          body { margin: 0; background: var(--bg); color: var(--ink); font: 16px/1.5 "IBM Plex Sans", system-ui, -apple-system, "Segoe UI", sans-serif; }
          main { max-width: 60rem; margin: 0 auto; padding: 20px 16px 48px; }
          .top { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px; }
          .brand { display: inline-flex; align-items: center; gap: 10px; font-weight: 600; font-size: 1.1rem; }
          .brand svg { width: 28px; height: 28px; }
          .tag { font-size: .72rem; font-weight: 600; letter-spacing: .05em; text-transform: uppercase; color: var(--muted); border: 1px solid var(--line); border-radius: 4px; padding: 1px 6px; }
          .tag.warn { color: var(--warn); border-color: currentColor; }
          h1 { font-size: clamp(1.6rem, 4vw, 2.1rem); letter-spacing: -.01em; margin: 28px 0 4px; }
          .lede { margin: 0 0 8px; color: var(--muted); max-width: 40rem; }
          h2 { font-size: .8rem; font-weight: 600; letter-spacing: .06em; text-transform: uppercase; color: var(--muted); margin: 24px 0 8px; }
          .screens { display: grid; grid-template-columns: repeat(auto-fill, minmax(16rem, 1fr)); gap: 12px; }
          .screen { display: grid; grid-template-columns: 40px 1fr; gap: 2px 12px; align-items: start; text-align: left; font: inherit; color: inherit; background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 16px; min-height: 112px; cursor: pointer; }
          .screen svg { grid-row: span 3; width: 40px; height: 40px; color: var(--accent); }
          .screen .what { font-weight: 600; font-size: 1.1rem; }
          .screen .who { color: var(--muted); font-size: .94rem; }
          .screen .kind { font-size: .8rem; color: var(--muted); margin-top: 4px; }
          .screen .kind::after { content: " · open →"; color: var(--accent); font-weight: 600; }
          .screen:hover, .screen:focus-visible { border-color: var(--accent); box-shadow: inset 4px 0 0 var(--accent); }
          :focus-visible { outline: 3px solid var(--accent); outline-offset: 2px; }
          .note { margin-top: 28px; background: var(--card); border: 1px solid var(--line); border-left: 4px solid var(--warn); border-radius: 10px; padding: 16px; }
          .note h2 { margin: 0 0 6px; color: var(--ink); font-size: 1.05rem; letter-spacing: 0; text-transform: none; }
          .note p { margin: 0 0 10px; }
          .cmd { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 12px; }
          code { font: 600 .95rem/1.4 "IBM Plex Mono", ui-monospace, Menlo, monospace; background: var(--code); border-radius: 6px; padding: 8px 10px; overflow-wrap: anywhere; }
          .pin { font: 700 1.15rem "IBM Plex Mono", ui-monospace, Menlo, monospace; letter-spacing: .12em; }
          .small { font: inherit; font-weight: 600; min-height: 44px; padding: 8px 14px; border-radius: 8px; border: 1px solid var(--accent); background: transparent; color: var(--accent); cursor: pointer; }
          .small:hover, .small:focus-visible { background: var(--accent); color: var(--on-accent); }
          .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(10rem, 1fr)); gap: 8px; }
          details { margin-top: 24px; border-top: 1px solid var(--line); padding-top: 12px; }
          summary { cursor: pointer; font-weight: 600; padding: 10px 0; }
          details h3 { font-size: 1rem; margin: 16px 0 6px; }
          details p { margin: 0 0 8px; color: var(--muted); }
          #status { position: sticky; top: 0; z-index: 1; margin: 12px 0 0; padding: 10px 12px; border-radius: 8px; background: var(--card); border: 1px solid var(--accent); font-weight: 600; }
          #status:empty { display: none; }
          #status.bad { border-color: var(--warn); }
          #status.bad { color: var(--warn); }
          [aria-busy="true"] { cursor: wait; }
          a { color: var(--accent); }
          .sprite { position: absolute; }
        </style>
        </head>
        <body>
        <svg class="sprite" width="0" height="0" aria-hidden="true">
          <symbol id="i-desk" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="4" width="18" height="12" rx="1.5"/><path d="M9 20h6M12 16v4"/></symbol>
          <symbol id="i-tablet" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="5" y="2.5" width="14" height="19" rx="2"/><path d="M11 18.5h2"/></symbol>
          <symbol id="i-laptop" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="5" y="5" width="14" height="10" rx="1"/><path d="M2.5 19h19"/></symbol>
          <symbol id="i-token" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="2.5" y="4" width="19" height="13" rx="1.5"/><path d="M7 8.5h3M7 12.5h2M13.5 8v5M16.5 8v5"/><path d="M8 21l4-4 4 4"/></symbol>
          <symbol id="i-grid" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/></symbol>
          <symbol id="i-tv" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="2.5" y="4" width="19" height="13" rx="1.5"/><path d="M8 21l4-4 4 4"/></symbol>
        </svg>
        <main>
          <header class="top">
            <span class="brand"><svg viewBox="0 0 32 32" aria-hidden="true"><rect width="32" height="32" rx="7" fill="#1e293b"/><path d="M6 17h5l2.5-6 4 11 2.5-5H26" stroke="#7fb8d6" stroke-width="2.5" stroke-linejoin="round" stroke-linecap="round" fill="none"/></svg>TriageHub <span class="tag">Synthetic</span></span>
            <span class="tag warn">Demo stack only</span>
          </header>
          <h1>Open a screen</h1>
          <p class="lede">One click opens that screen of site S01's emergency department, already signed in. Every patient is made up.</p>
          <p class="lede"><strong>Each click turns this window into that screen.</strong> To see all screens at once, use the command at the bottom.</p>
          <div id="status" role="status" aria-live="polite"></div>

          <h2>In the emergency department</h2>
          <div class="screens">
            <button type="button" class="screen" aria-label="Registration desk (desk computer)" aria-describedby="who-desk" data-screen="desk" data-device="desk" data-role="DEO"><svg aria-hidden="true"><use href="#i-desk"/></svg><span class="what">Registration desk</span><span class="who" id="who-desk">The data entry operator registers each arrival and prints the token.</span><span class="kind">Desk computer</span></button>
            <button type="button" class="screen" aria-label="Triage nurse (tablet)" aria-describedby="who-nurse" data-screen="nurse" data-device="tablet" data-role="Nurse"><svg aria-hidden="true"><use href="#i-tablet"/></svg><span class="what">Triage nurse</span><span class="who" id="who-nurse">The nurse records vital signs and gets the zone: Red, Yellow or Green.</span><span class="kind">Tablet</span></button>
            <button type="button" class="screen" aria-label="Doctor (laptop)" aria-describedby="who-doctor" data-screen="doctor" data-device="laptop" data-role="Doctor"><svg aria-hidden="true"><use href="#i-laptop"/></svg><span class="what">Doctor</span><span class="who" id="who-doctor">The ED doctor works through the zone board, most urgent first.</span><span class="kind">Laptop</span></button>
          </div>

          <h2>On the walls</h2>
          <div class="screens">
            <button type="button" class="screen" aria-label="Staff wall TV (tv, no sign-in)" aria-describedby="who-wall" data-screen="wall" data-device="wall_board" data-role=""><svg aria-hidden="true"><use href="#i-tv"/></svg><span class="what">Staff wall TV</span><span class="who" id="who-wall">Nurses and doctors at the station see every zone's queue and waits. No names.</span><span class="kind">TV, no sign-in</span></button>
            <button type="button" class="screen" aria-label="Waiting-room TV (tv, no sign-in)" aria-describedby="who-waiting-room" data-screen="waiting-room" data-device="display" data-role=""><svg aria-hidden="true"><use href="#i-token"/></svg><span class="what">Waiting-room TV</span><span class="who" id="who-waiting-room">Patients and relatives see which token is called and who is waiting.</span><span class="kind">TV, no sign-in</span></button>
          </div>

          <h2>At the trial office</h2>
          <div class="screens">
            <button type="button" class="screen" aria-label="Seven-site overview (laptop)" aria-describedby="who-overview" data-screen="overview" data-device="laptop" data-role="Coordinator"><svg aria-hidden="true"><use href="#i-grid"/></svg><span class="what">Seven-site overview</span><span class="who" id="who-overview">The trial coordinator compares all seven hospitals.</span><span class="kind">Laptop</span></button>
            <button type="button" class="screen" aria-label="Study data (laptop)" aria-describedby="who-analyst" data-screen="study-data" data-device="laptop" data-role="Analyst"><svg aria-hidden="true"><use href="#i-laptop"/></svg><span class="what">Study data</span><span class="who" id="who-analyst">The data analyst checks the data, asks the hospitals and locks the files.</span><span class="kind">Laptop</span></button>
          </div>

          <section class="note" aria-labelledby="one-device">
            <h2 id="one-device">One browser window is one device</h2>
            <p>Opening another screen in this window replaces the one before. To see every screen side by side, each in its own window, run this in the project folder on the Mac:</p>
            <div class="cmd"><code id="cmd">deploy/demo/open-ed.sh --all</code><button type="button" class="small" id="copy">Copy</button></div>
            <p>When a screen locks, unlock it with the PIN <span class="pin">{{DevPin}}</span>. A laptop at the trial office asks for the password <strong>dev-only-pass</strong> instead.</p>
          </section>

          <details>
            <summary>Other roles and devices, step by step</summary>
            <h3>Step 1: use this browser as…</h3>
            <p>Do this once per browser (again after the database is reset).</p>
            <div class="grid">
              <button type="button" class="small" data-kind="desk">Registration desk</button>
              <button type="button" class="small" data-kind="tablet">Tablet / phone</button>
              <button type="button" class="small" data-kind="laptop">Laptop</button>
              <button type="button" class="small" data-kind="wall_board">Staff wall TV</button>
              <button type="button" class="small" data-kind="display">Waiting-room TV</button>
            </div>
            <h3>Step 2: sign in as…</h3>
            <p>Not for the two TVs: they never sign in.</p>
            <div class="grid">
              <button type="button" class="small" data-role="DEO">DEO (desk)</button>
              <button type="button" class="small" data-role="Nurse">Nurse</button>
              <button type="button" class="small" data-role="Doctor">Doctor</button>
              <button type="button" class="small" data-role="HospitalManager">Manager</button>
              <button type="button" class="small" data-role="Admin">Admin (live ops)</button>
              <button type="button" class="small" data-role="Coordinator">Coordinator</button>
              <button type="button" class="small" data-role="Analyst">Data analyst</button>
              <button type="button" class="small" data-role="Biostatistician">Biostatistician</button>
              <button type="button" class="small" data-role="PI">Principal investigator</button>
              <button type="button" class="small" data-role="ClinicalArchitect">Clinical architect</button>
            </div>
            <p>Admin, Coordinator, Principal investigator, Data analyst and Biostatistician are central roles: use a Laptop browser; the lock screen asks for the password <strong>dev-only-pass</strong>.</p>
          </details>
          <p><a href="/signin?manual=1">Use the real sign-in screen instead</a> (user name, password and PIN).</p>
        </main>
        <script>
          const status = document.getElementById('status');
          const say = (text, bad) => { status.textContent = text; status.className = bad ? 'bad' : ''; };
          const go = (path) => { say('Opening…'); location.assign(path); };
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
          // The kind of device this browser is now: a signed-in device or a paired TV says so; anything else is null.
          async function currentKind() {
            const r = await fetch('/api/v1/session', { credentials: 'same-origin' });
            return r.ok ? (await r.json()).deviceKind : null;
          }
          const SCREEN = { wall_board: '/wall', display: '/display' };
          // One screen: make this browser that kind of device (only when it is another kind or none), sign in, open it.
          // Signed out (a shift ended, a lock): this browser may still be the right kind of device, so try signing in
          // first and keep it when the server says it is that kind; a new device is made only when it is not.
          async function openScreen(device, role) {
            const kind = await currentKind();
            if (role && kind === null) {
              const first = await post('/api/v1/dev/session', { role });
              if (first.ok && first.json.deviceKind === device) return go('/');
            }
            if (kind !== device) {
              const made = await post('/api/v1/dev/device', { kind: device });
              if (!made.ok) return say('Could not set up this browser (' + made.status + ').', true);
            }
            if (!role) return go(SCREEN[device]);
            const signedIn = await post('/api/v1/dev/session', { role });
            if (signedIn.ok) return go('/');
            say('Could not sign in (' + signedIn.status + ').', true);
          }
          async function enrol(kind) {
            const r = await post('/api/v1/dev/device', { kind });
            if (r.ok && SCREEN[r.json.kind]) return go(SCREEN[r.json.kind]);
            say(r.ok ? 'This browser is now a ' + r.json.kind + ' of site S01. Now pick who signs in.' : 'Could not set up this browser (' + r.status + ').', !r.ok);
          }
          async function signIn(role) {
            const r = await post('/api/v1/dev/session', { role });
            if (r.ok) return go('/');
            say(r.status === 401 ? 'Do step 1 first: this browser is not set up yet.' : 'Could not sign in (' + r.status + ').', true);
          }
          // One click at a time; nothing is disabled, so keyboard focus stays on the pressed button.
          let busy = false;
          async function run(work) {
            if (busy) return;
            busy = true; document.body.setAttribute('aria-busy', 'true');
            try { await work(); } catch { say('The app is not answering. Is the stack running?', true); } finally { busy = false; document.body.removeAttribute('aria-busy'); }
          }
          document.querySelectorAll('button[data-screen]').forEach(b => b.addEventListener('click', () => run(() => openScreen(b.dataset.device, b.dataset.role))));
          document.querySelectorAll('button[data-kind]').forEach(b => b.addEventListener('click', () => run(() => enrol(b.dataset.kind))));
          document.querySelectorAll('button[data-role]:not([data-screen])').forEach(b => b.addEventListener('click', () => run(() => signIn(b.dataset.role))));
          document.getElementById('copy').addEventListener('click', async () => {
            const text = document.getElementById('cmd').textContent;
            try { await navigator.clipboard.writeText(text); say('Copied. Paste it into Terminal in the project folder.'); }
            catch { getSelection().selectAllChildren(document.getElementById('cmd')); say('Selected: press Cmd+C to copy.'); }
          });
          // One address per demo window (deploy/demo/open-ed.sh): #device=tablet&role=Nurse, #device=wall_board, #device=display.
          const auto = new URLSearchParams(location.hash.slice(1));
          if (auto.get('device')) run(() => openScreen(auto.get('device'), auto.get('role') || ''));
        </script>
        </body>
        </html>
        """;
}
