using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The ED pulse on sign-in (docs/design/DESIGN.md §Sign-in): <c>GET /pulse</c> gives a registered ED device (triage tablet,
/// registration desk, doctor workstation) its own site's open arrivals per zone and each group's longest wait, before anyone
/// signs in. Counts and minutes only: never a token, name or id. A laptop (central team), a paired screen and an unregistered
/// browser get no counts. Tests in this class share one database, so each reads the change its own arrivals make.
/// </summary>
public sealed class PulseTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly string[] Fields = ["waiting", "red", "yellow", "green", "deceased", "longest"];
    private static readonly string[] Groups = ["waiting", "red", "yellow", "green"];

    private async Task<Browser> SignedInAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static async Task<JsonElement> PulseAsync(Browser device)
    {
        var response = await device.GetAsync("/api/v1/pulse");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static int Count(JsonElement pulse, string group) => pulse.GetProperty(group).GetInt32();

    private static int? Longest(JsonElement pulse, string group) =>
        pulse.GetProperty("longest").GetProperty(group) is { ValueKind: JsonValueKind.Number } m ? m.GetInt32() : null;

    private static Task TriageAsync(Browser nurse, Guid arrival, DateTimeOffset at, string zone) =>
        Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(at, zone, zone, TriageTests.Inputs(_ => { }))),
            HttpStatusCode.Created);

    private static async Task Expect(Task<HttpResponseMessage> request, HttpStatusCode status) => Assert.Equal(status, (await request).StatusCode);

    [Theory]
    [InlineData("tablet")]
    [InlineData("desk")]
    [InlineData("workstation")]
    public async Task A_registered_ED_device_reads_its_site_counts_before_anyone_signs_in(string kind)
    {
        var (device, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var before = await PulseAsync(device);

        await LiveUpdateTests.RegisterAsync(desk);
        var (red, _, _) = await LiveUpdateTests.RegisterAsync(desk);
        var (green, _, _) = await LiveUpdateTests.RegisterAsync(desk);
        await TriageAsync(nurse, red, env.Clock.Now, "red");
        await TriageAsync(nurse, green, env.Clock.Now, "green");
        var after = await PulseAsync(device);

        Assert.Equal(Fields, after.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(Groups, after.GetProperty("longest").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(Count(before, "waiting") + 1, Count(after, "waiting"));
        Assert.Equal(Count(before, "red") + 1, Count(after, "red"));
        Assert.Equal(Count(before, "yellow"), Count(after, "yellow"));
        Assert.Equal(Count(before, "green") + 1, Count(after, "green"));
        Assert.NotNull(Longest(after, "red"));
        Assert.NotNull(Longest(after, "waiting"));
    }

    [Fact]
    public async Task The_longest_wait_counts_from_arrival_and_leaves_out_patients_a_doctor_has_seen()
    {
        var (device, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site2, "tablet");
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site2);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site2, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site2);
        var start = env.Clock.Now;
        // Seen first; the one still waiting arrives 10 min later (inside the 15 min idle limit of the signed-in staff).
        var (seen, _, _) = await LiveUpdateTests.RegisterAsync(desk);
        await TriageAsync(nurse, seen, env.Clock.Now, "yellow");
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{seen}/seen", new { }), HttpStatusCode.NoContent);
        env.Clock.Now = start.AddMinutes(10);
        var (waiting, _, _) = await LiveUpdateTests.RegisterAsync(desk);
        await TriageAsync(nurse, waiting, env.Clock.Now, "yellow");
        // The device reads with its credential alone, so no session needs to stay alive while time passes.
        env.Clock.Now = start.AddMinutes(510);
        JsonElement pulse;
        try
        {
            pulse = await PulseAsync(device);
        }
        finally
        {
            env.Clock.Now = start;
        }

        Assert.True(Count(pulse, "yellow") >= 2);
        Assert.Equal(500, Longest(pulse, "yellow"));
    }

    [Fact]
    public async Task Fails_safe_a_zone_the_pulse_does_not_show_counts_as_Red_never_dropped()
    {
        var (device, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "tablet");
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var before = await PulseAsync(device);
        var (arrival, _, _) = await LiveUpdateTests.RegisterAsync(desk);
        await TriageAsync(nurse, arrival, env.Clock.Now, "green");

        await Sql.ExecuteAsync(env.Database.Superuser, $"update triage.arrival_state set current_zone = 'black' where arrival_id = '{arrival}'");
        var after = await PulseAsync(device);

        Assert.Equal(Count(before, "red") + 1, Count(after, "red"));
        Assert.Equal(Count(before, "green"), Count(after, "green"));
    }

    [Fact]
    public async Task A_device_reads_only_its_own_site()
    {
        var (site2, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site2, "desk");
        var desk1 = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var before = await PulseAsync(site2);

        await LiveUpdateTests.RegisterAsync(desk1);

        Assert.Equal(Count(before, "waiting"), Count(await PulseAsync(site2), "waiting"));
    }

    [Fact]
    public async Task Counts_and_minutes_only_never_a_token_name_or_id()
    {
        var (device, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "tablet");
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var (arrival, token, name) = await LiveUpdateTests.RegisterAsync(desk);

        var raw = await (await device.GetAsync("/api/v1/pulse")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(name, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($"\"{token}\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(arrival.ToString(), raw, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("laptop")]
    [InlineData("display")]
    [InlineData("wall_board")]
    public async Task A_laptop_or_a_paired_screen_gets_no_counts(string kind)
    {
        var (device, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);

        var response = await device.GetAsync("/api/v1/pulse");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("pulse_not_here", await Browser.CodeAsync(response));
    }

    [Fact]
    public async Task An_unregistered_browser_gets_no_counts()
    {
        var response = await env.NewBrowser().GetAsync("/api/v1/pulse");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
