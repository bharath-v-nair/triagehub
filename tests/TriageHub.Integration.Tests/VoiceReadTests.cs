using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Voice entry of vital signs over HTTP (ADR 0048) against PostgreSQL. The model's answers are the shipped recordings,
/// written by hand; one of them proposes yesterday's blood pressure, which the check must refuse.
/// </summary>
public sealed class VoiceReadTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static async Task<HttpResponseMessage> ReadAsync(Browser browser, string? transcript) =>
        await browser.SendAsync(HttpMethod.Post, "/api/v1/ai/voice/read", new { transcript });

    private async Task<Browser> NurseAsync(string mode = "Replay", bool on = true)
    {
        var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = mode, ["Ai:FeaturesOnByDefault"] = on ? "true" : "false" });
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk", api);
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static string Show(JsonElement reply) => string.Join(' ', reply.GetProperty("values").EnumerateArray().Select(v => $"{v.GetProperty("sign")}={v.GetProperty("value")}{v.GetProperty("unit")}")
        .Concat(reply.GetProperty("refused").EnumerateArray().Select(r => $"{r.GetProperty("sign")}:{r.GetProperty("problem")}")));

    [Fact]
    public async Task Values_come_back_checked_with_their_words_and_the_nurse_can_review_them()
    {
        var nurse = await NurseAsync();

        var reply = await Browser.JsonAsync(await ReadAsync(nurse, "Pulse 98, no, 89, respiratory rate 22, pain score 6 out of 10"));

        Assert.Equal("read", reply.GetProperty("outcome").GetString());
        Assert.Equal("heartRate=89 respiratoryRate=22 painScore=6", Show(reply));
        Assert.Equal("Pulse 98, no, 89", reply.GetProperty("values")[0].GetProperty("heard").GetString());
        Assert.Equal(JsonValueKind.Null, reply.GetProperty("values")[0].GetProperty("soundsLike").ValueKind);
        var review = await nurse.SendAsync(HttpMethod.Post, $"/api/v1/ai/calls/{reply.GetProperty("callId").GetGuid()}/reviews",
            new { fields = new[] { new { field = "heartRate", decision = "accepted" } } });
        Assert.Equal(HttpStatusCode.Created, review.StatusCode);
    }

    [Fact]
    public async Task A_value_of_yesterday_that_the_model_proposes_stays_empty()
    {
        var reply = await Browser.JsonAsync(await ReadAsync(await NurseAsync(), "BP was 180 over 110 yesterday, now pulse 84, sugar 146"));

        Assert.Equal("heartRate=84 grbsMgDl=146 systolicBp:not_sure diastolicBp:not_sure", Show(reply));
    }

    [Theory]
    [InlineData("Off", true, "off")]
    [InlineData("Replay", false, "off")]
    [InlineData("Replay", true, "unavailable")] // no recording: like a provider that does not answer
    public async Task Without_an_answer_the_nurse_types_and_no_value_is_shown(string mode, bool on, string outcome)
    {
        var response = await ReadAsync(await NurseAsync(mode, on), "pulse 61, never recorded");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reply = await Browser.JsonAsync(response);
        Assert.Equal((outcome, ""), (reply.GetProperty("outcome").GetString(), Show(reply)));
    }

    [Fact]
    public async Task An_empty_or_very_long_text_is_a_bad_request()
    {
        var nurse = await NurseAsync();
        foreach (var text in new[] { null, "  ", new string('a', 601) })
        {
            Assert.Equal("invalid_transcript", await Browser.CodeAsync(await ReadAsync(nurse, text)));
        }
    }
}
