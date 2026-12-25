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

    private async Task<Browser> NurseAsync(string mode = "Replay", bool on = true, bool microphone = false, bool model = false)
    {
        var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = mode, ["Ai:FeaturesOnByDefault"] = on ? "true" : "false", ["Ai:VoiceMicrophone"] = microphone ? "true" : "false", ["Ai:VoiceModel"] = model ? "true" : "false" });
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
        var nurse = await NurseAsync(model: true);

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
        var reply = await Browser.JsonAsync(await ReadAsync(await NurseAsync(model: true), "BP was 180 over 110 yesterday, now pulse 84, sugar 146"));

        Assert.Equal("heartRate=84 grbsMgDl=146 systolicBp:not_sure diastolicBp:not_sure", Show(reply));
    }

    [Theory]
    [InlineData("Off", true)]
    [InlineData("Replay", false)]
    public async Task Off_gives_no_value_not_even_from_the_rules(string mode, bool on)
    {
        var response = await ReadAsync(await NurseAsync(mode, on), "pulse 61");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reply = await Browser.JsonAsync(response);
        Assert.Equal(("off", ""), (reply.GetProperty("outcome").GetString(), Show(reply)));
    }

    [Fact]
    public async Task By_default_no_model_is_asked_and_the_reply_says_that_the_rules_read()
    {
        var reply = await Browser.JsonAsync(await ReadAsync(await NurseAsync(), "Pulse 98, no, 89, respiratory rate 22, pain score 6 out of 10"));

        Assert.Equal(("read", "rules", Guid.Empty), (reply.GetProperty("outcome").GetString(), reply.GetProperty("readBy").GetString(), reply.GetProperty("callId").GetGuid()));
        Assert.Equal("heartRate=89 painScore=6 respiratoryRate=22", string.Join(' ', Show(reply).Split(' ').Order(StringComparer.Ordinal)));
    }

    [Theory] // no recording: like a provider that does not answer
    [InlineData("pulse 61, gave Dolo 650", "unavailable", "heartRate:not_sure")]
    [InlineData("pulse 61, BP 150/90", "read", "diastolicBp=90 heartRate=61 systolicBp=150")]
    [InlineData("pulse nearly 61", "unavailable", "heartRate:not_sure")]
    public async Task Without_an_answer_of_the_model_the_rules_read_alone(string text, string outcome, string shown)
    {
        var reply = await Browser.JsonAsync(await ReadAsync(await NurseAsync(model: true), text));

        Assert.Equal((outcome, "rules_fallback", Guid.Empty), (reply.GetProperty("outcome").GetString(), reply.GetProperty("readBy").GetString(), reply.GetProperty("callId").GetGuid()));
        Assert.All(reply.GetProperty("values").EnumerateArray().Where(v => v.GetProperty("sign").GetString() == "systolicBp"),
            v => Assert.Equal(("sounds_alike", "115"), (v.GetProperty("note").GetString(), v.GetProperty("soundsLike").GetString())));
        Assert.Equal(shown, string.Join(' ', Show(reply).Split(' ').Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData(false, "rules")]
    [InlineData(true, "model")]
    public async Task The_panel_learns_that_the_microphone_is_off_and_each_example_has_an_answer(bool model, string readBy)
    {
        var nurse = await NurseAsync(model: model);

        var voice = (await Browser.JsonAsync(await nurse.GetAsync("/api/v1/ai/features"))).GetProperty("voice");

        Assert.False(voice.GetProperty("microphone").GetBoolean());
        var examples = voice.GetProperty("examples").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(4, examples.Count);
        foreach (var example in examples)
        {
            var reply = await Browser.JsonAsync(await ReadAsync(nurse, example));
            Assert.Equal((readBy, "read"), (reply.GetProperty("readBy").GetString(), reply.GetProperty("outcome").GetString()));
        }

        // No recorded answers, no made-up sentences; and the microphone follows its setting.
        var off = await NurseAsync("Off", microphone: true);
        voice = (await Browser.JsonAsync(await off.GetAsync("/api/v1/ai/features"))).GetProperty("voice");
        Assert.True(voice.GetProperty("microphone").GetBoolean());
        Assert.Empty(voice.GetProperty("examples").EnumerateArray());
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
