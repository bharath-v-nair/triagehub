using System.Net;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Devices in Kerala may send times in India time (<c>+05:30</c>). The API reads every time as the same instant in UTC, so a
/// write never fails on the offset, the stored instant is the one sent, and the IST day still comes from the instant.
/// </summary>
public sealed class OffsetTimeTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    private async Task<Browser> SignedInAsync(string role, ApiFactory api, string kind)
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind, api);
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private Task<string> EpochAsync(string sql) => env.ScalarAsync($"select extract(epoch from ({sql}))::bigint");

    [Fact]
    public async Task An_arrival_and_a_triage_sent_in_india_time_are_stored_at_the_same_instant_in_utc()
    {
        // A day of this test's own (the shared clock only moves forward; tokens are numbered per site per IST day).
        var clock = new TestClock { Now = new DateTimeOffset(2027, 3, 3, 6, 0, 0, TimeSpan.Zero) };
        await using var api = env.Create(clock: clock);
        var desk = await SignedInAsync("DEO", api, "desk");
        var nurse = await SignedInAsync("Nurse", api, "tablet");
        var arrivalId = Guid.CreateVersion7();
        var arrivedAt = new DateTimeOffset(2027, 3, 3, 11, 15, 0, Ist); // 05:45Z

        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals",
            RegistrationTests.Register(arrivalId, more: new { arrivedAt = "2027-03-03T11:15:00+05:30" }), activity: true);
        var triaged = await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrivalId}/triages",
            TriageTests.Triage(new DateTimeOffset(2027, 3, 3, 11, 20, 0, Ist)), deviceTime: clock.Now.ToOffset(Ist));

        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var returned = (await Browser.JsonAsync(registered)).GetProperty("arrivedAt").GetDateTimeOffset();
        Assert.Equal(arrivedAt.UtcTicks, returned.UtcTicks);
        Assert.Equal(TimeSpan.Zero, returned.Offset);
        Assert.Equal(arrivedAt.ToUnixTimeSeconds().ToString(), await EpochAsync($"select arrived_at from registration.arrival where id = '{arrivalId}'"));
        Assert.Equal(HttpStatusCode.Created, triaged.StatusCode);
        var flags = (await Browser.JsonAsync(triaged)).GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()).ToList();
        Assert.DoesNotContain("clock_skew", flags);
        Assert.DoesNotContain("device_time_missing", flags);
        Assert.DoesNotContain("performed_at_in_future", flags);
        Assert.Equal(new DateTimeOffset(2027, 3, 3, 5, 50, 0, TimeSpan.Zero).ToUnixTimeSeconds().ToString(),
            await EpochAsync($"select performed_at from triage.triage where arrival_id = '{arrivalId}'"));
    }

    [Fact]
    public async Task A_stub_triage_at_half_past_midnight_india_time_matches_the_token_of_that_india_day()
    {
        // 19:05Z on 7 Mar is 00:35 IST on 8 Mar: the token belongs to 8 Mar (IST), while the UTC date is still 7 Mar.
        var clock = new TestClock { Now = new DateTimeOffset(2027, 3, 7, 19, 5, 0, TimeSpan.Zero) };
        await using var api = env.Create(clock: clock);
        var desk = await SignedInAsync("DEO", api, "desk");
        var nurse = await SignedInAsync("Nurse", api, "tablet");
        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals",
            RegistrationTests.Register(more: new { arrivedAt = "2027-03-08T00:30:00+05:30" }), activity: true);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var body = await Browser.JsonAsync(registered);
        var arrival = body.GetProperty("arrivalId").GetGuid();
        var stub = Guid.CreateVersion7();

        var response = await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{stub}/triages",
            TriageTests.Triage(new DateTimeOffset(2027, 3, 8, 0, 33, 0, Ist), stubToken: body.GetProperty("token").GetString()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(arrival, (await Browser.JsonAsync(response)).GetProperty("arrivalId").GetGuid());
        Assert.Equal("2027-03-08", await env.ScalarAsync($"select token_day::text from registration.arrival where id = '{arrival}'"));
        Assert.Equal(new DateTimeOffset(2027, 3, 7, 19, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds().ToString(),
            await EpochAsync($"select arrived_at from registration.arrival where id = '{arrival}'"));
    }
}
