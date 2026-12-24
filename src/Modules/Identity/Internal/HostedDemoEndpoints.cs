using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TriageHub.BuildingBlocks.Auditing;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// The hosted demo's one-tap sign-in page and routes. Mapped only when <c>Demo:Enabled</c> is true (on in the hosted demo,
/// off by default), in any environment: the dev routes stay Development-only. The routes reuse the dev endpoints' code; what
/// is different is the page and the roles on offer. Admin and the hospital manager are not offered, so the live link
/// never signs a visitor in as them. Staff are synthetic and share one PIN (<see cref="DevEndpoints.DevPin"/>).
/// <list type="bullet">
/// <item><c>GET /try</c> the page · <c>GET /try/info</c> the page address and PIN for the app's lock screen.</item>
/// <item><c>POST /try/device</c> makes this browser a device of site S01 · <c>POST /try/session</c> starts a shift for the role.</item>
/// </list>
/// </summary>
internal static class HostedDemoEndpoints
{
    public const string StartPage = "/api/v1/try";

    private static readonly string[] Roles = ["DEO", "Nurse", "Doctor", "Coordinator", "Analyst"];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/try", () => TypedResults.Content(Page, "text/html; charset=utf-8")).WithoutSession();
        api.MapGet("/try/info", () => TypedResults.Ok(new { pin = DevEndpoints.DevPin, startPage = StartPage })).WithoutSession();
        api.MapPost("/try/device", DevEndpoints.EnrolDeviceAsync).WithoutSession().LimitByIp().AllowWithoutIdempotencyKey();
        api.MapPost("/try/session", SignInAsync).DeviceOnly().LimitByIp().AllowWithoutIdempotencyKey();
    }

    private static Task<IResult> SignInAsync(
        DevSignInRequest body, CurrentDevice currentDevice, RequestTransaction tx, RequestActor actor, SystemWork work, SessionRules rules,
        TimeProvider time, IdentityDbContext db, AuditWriter audit, IIdGenerator ids, HttpContext http, CancellationToken cancel) =>
        DevEndpoints.SignInCoreAsync(body, Roles, currentDevice, tx, actor, work, rules, time, db, audit, ids, http, cancel);

    private const string Page = $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex">
        <title>Try TriageHub</title>
        <style>
          :root { color-scheme: light dark; --bg: #f5f3ee; --card: #fff; --ink: #1e293b; --muted: #556070; --line: #a8a090; --accent: #155e75; --warn: #8a4b00; --banner: #fff3d6; }
          @media (prefers-color-scheme: dark) { :root { --bg: #11161b; --card: #1a2128; --ink: #e6e9ee; --muted: #a2acb9; --line: #4a5561; --accent: #7fb8d6; --warn: #f0b060; --banner: #3a2c10; } }
          * { box-sizing: border-box; }
          body { margin: 0; background: var(--bg); color: var(--ink); font: 16px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif; }
          .banner { background: var(--banner); color: var(--warn); border-bottom: 1px solid var(--warn); text-align: center; font-weight: 600; padding: 8px 16px; }
          main { max-width: 56rem; margin: 0 auto; padding: 16px 16px 48px; }
          h1 { font-size: clamp(1.6rem, 4vw, 2.1rem); margin: 20px 0 4px; }
          .lede { margin: 0 0 16px; color: var(--muted); max-width: 40rem; }
          .screens { display: grid; grid-template-columns: repeat(auto-fill, minmax(15rem, 1fr)); gap: 12px; }
          .screen { text-align: left; font: inherit; color: inherit; background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 16px; min-height: 96px; cursor: pointer; display: grid; gap: 2px; }
          .screen .what { font-weight: 600; font-size: 1.1rem; }
          .screen .who { color: var(--muted); font-size: .94rem; }
          .screen:hover, .screen:focus-visible { border-color: var(--accent); box-shadow: inset 4px 0 0 var(--accent); }
          :focus-visible { outline: 3px solid var(--accent); outline-offset: 2px; }
          .note { margin-top: 24px; color: var(--muted); }
          .pin { font: 700 1.1rem ui-monospace, Menlo, monospace; letter-spacing: .12em; color: var(--ink); }
          #status { margin: 12px 0 0; padding: 10px 12px; border-radius: 8px; background: var(--card); border: 1px solid var(--accent); font-weight: 600; }
          #status:empty { display: none; }
          #status.bad { border-color: var(--warn); color: var(--warn); }
          a { color: var(--accent); }
        </style>
        </head>
        <body>
        <div class="banner" role="note">Demo · synthetic patients</div>
        <main>
          <h1>Try TriageHub</h1>
          <p class="lede">An emergency-department triage system. One tap opens a screen, already signed in. Every patient is made up.</p>
          <div id="status" role="status" aria-live="polite"></div>
          <div class="screens">
            <button type="button" class="screen" aria-describedby="who-desk" data-screen="desk" data-device="desk" data-role="DEO"><span class="what">Desk</span><span class="who" id="who-desk">Registers each arrival and prints the token.</span></button>
            <button type="button" class="screen" aria-describedby="who-nurse" data-screen="nurse" data-device="tablet" data-role="Nurse"><span class="what">Nurse</span><span class="who" id="who-nurse">Records vital signs and gets the zone: Red, Yellow or Green.</span></button>
            <button type="button" class="screen" aria-describedby="who-doctor" data-screen="doctor" data-device="laptop" data-role="Doctor"><span class="what">Doctor</span><span class="who" id="who-doctor">Works through the zone board, most urgent first.</span></button>
            <button type="button" class="screen" aria-describedby="who-coordinator" data-screen="coordinator" data-device="laptop" data-role="Coordinator"><span class="what">Coordinator</span><span class="who" id="who-coordinator">Compares all seven hospitals of the trial.</span></button>
            <button type="button" class="screen" aria-describedby="who-analyst" data-screen="analyst" data-device="laptop" data-role="Analyst"><span class="what">Data analyst</span><span class="who" id="who-analyst">Checks the study data, asks the hospitals, locks the files for analysis.</span></button>
            <button type="button" class="screen" aria-describedby="who-wall" data-screen="wall" data-device="wall_board" data-role=""><span class="what">Wall board</span><span class="who" id="who-wall">The staff TV: every zone's queue and waits. No names.</span></button>
            <button type="button" class="screen" aria-describedby="who-tv" data-screen="tv" data-device="display" data-role=""><span class="what">TV</span><span class="who" id="who-tv">The waiting-room TV: which token is called.</span></button>
          </div>
          <p class="note">One browser window is one device: a new tap replaces the screen before. When a screen locks, the PIN is <span class="pin">{{DevEndpoints.DevPin}}</span> (the same for every demo user; the Coordinator and the Data analyst have none: if the screen locks, tap the role again). The first tap can take a minute while the free server wakes up.</p>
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
          async function currentKind() {
            const r = await fetch('/api/v1/session', { credentials: 'same-origin' });
            return r.ok ? (await r.json()).deviceKind : null;
          }
          const SCREEN = { wall_board: '/wall', display: '/display' };
          // Make this browser that kind of device (only when it is another kind or none), sign the role in, open the screen.
          async function openScreen(device, role) {
            const kind = await currentKind();
            if (role && kind === null) {
              const first = await post('/api/v1/try/session', { role });
              if (first.ok && first.json.deviceKind === device) return go('/');
            }
            if (kind !== device) {
              const made = await post('/api/v1/try/device', { kind: device });
              if (!made.ok) return say('Could not set up this browser (' + made.status + ').', true);
            }
            if (!role) return go(SCREEN[device]);
            const signedIn = await post('/api/v1/try/session', { role });
            if (signedIn.ok) return go('/');
            say('Could not sign in (' + signedIn.status + ').', true);
          }
          let busy = false;
          document.querySelectorAll('button[data-screen]').forEach(b => b.addEventListener('click', async () => {
            if (busy) return;
            busy = true; document.body.setAttribute('aria-busy', 'true'); say('Waking the demo…');
            try { await openScreen(b.dataset.device, b.dataset.role); } catch { say('The demo is not answering yet. Wait a minute and tap again.', true); } finally { busy = false; document.body.removeAttribute('aria-busy'); }
          }));
        </script>
        </body>
        </html>
        """;
}
