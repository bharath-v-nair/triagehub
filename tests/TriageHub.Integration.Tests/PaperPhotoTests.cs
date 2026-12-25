using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Paper.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The photo of a paper form over HTTP (ADR 0051). The answers for the two example forms are recordings written by hand. The
/// seeded hospital has no paper period, so a test that needs the date gives it one.
/// </summary>
public sealed class PaperPhotoTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Url = "/api/v1/paper/photo/read";

    [Fact]
    public async Task A_photo_becomes_proposals_and_what_cannot_be_read_is_named()
    {
        var desk = await StaffAsync("DEO");
        var reply = await Browser.JsonAsync(await desk.PostAsync(Url, new { photo = Example(2) }));

        Assert.Equal("read", reply.GetProperty("outcome").GetString());
        Assert.Equal("examinedAt=11:40 age=9years sex=female respiratoryRate=22 spo2=98 heartRate=96 avpu=alert", Show(reply));
        Assert.Equal("patent_airway,open_closed_fractures_of_hand_foot", Join(reply, "boxes"));
        Assert.Equal("fall_from_less_than_5_stairs", Join(reply, "unsureBoxes"));
        // This hospital has no paper period, so no date fits it.
        Assert.Equal("day,systolicBp,temperature", Join(reply, "unreadable"));

        var review = await desk.PostAsync($"/api/v1/ai/calls/{reply.GetProperty("callId").GetGuid()}/reviews", new { fields = new[] { new { field = "spo2", decision = "accepted" } } });
        Assert.Equal(HttpStatusCode.Created, review.StatusCode);
    }

    [Theory]
    [InlineData("Off", true, true)]
    [InlineData("Replay", false, true)]
    [InlineData("Replay", true, false)] // the switch of the hospital is on, the setting for photos is not
    public async Task Off_reads_nothing(string mode, bool on, bool photos)
    {
        var reply = await Browser.JsonAsync(await (await StaffAsync("DEO", mode, on, photos)).PostAsync(Url, new { photo = Example(1) }));
        Assert.Equal(("off", ""), (reply.GetProperty("outcome").GetString(), Show(reply)));
    }

    [Fact]
    public async Task A_photo_that_no_model_answers_gives_no_value()
    {
        var other = Example(1);
        other[^3] ^= 1;
        var reply = await Browser.JsonAsync(await (await StaffAsync("DEO")).PostAsync(Url, new { photo = other }));
        Assert.Equal(("unavailable", ""), (reply.GetProperty("outcome").GetString(), Show(reply)));
    }

    [Fact]
    public async Task Only_the_people_who_key_in_forms_read_a_photo()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await (await StaffAsync("Nurse")).PostAsync(Url, new { photo = Example(1) })).StatusCode);
    }

    private static readonly byte[] Jfif = [0xFF, 0xE0, 0, 16, .. new byte[14]];

    [Fact]
    public void Only_a_small_jpeg_without_the_cameras_data_is_taken()
    {
        Assert.Null(PaperPhoto.Problem(Example(1)));
        Assert.NotNull(PaperPhoto.Problem(null));
        Assert.NotNull(PaperPhoto.Problem([0x89, 0x50, 0x4E, 0x47, 0x0D]));
        Assert.NotNull(PaperPhoto.Problem([0xFF, 0xD8, .. new byte[PaperPhoto.MaxBytes]]));
        // JFIF first, then the Exif segment that a camera writes.
        Assert.Equal("The photo still holds the camera's data", PaperPhoto.Problem([0xFF, 0xD8, .. Jfif, 0xFF, 0xE1, 0, 4, 1, 1, 0xFF, 0xDA, 0, 2]));
        Assert.Null(PaperPhoto.Problem([0xFF, 0xD8, .. Jfif, 0xFF, 0xDA, 0, 2]));
        // A comment, a colour profile and a header with a second small picture in it.
        Assert.NotNull(PaperPhoto.Problem([0xFF, 0xD8, .. Jfif, 0xFF, 0xFE, 0, 4, 1, 1, 0xFF, 0xDA, 0, 2]));
        Assert.NotNull(PaperPhoto.Problem([0xFF, 0xD8, 0xFF, 0xE2, 0, 4, 1, 1, 0xFF, 0xDA, 0, 2]));
        Assert.NotNull(PaperPhoto.Problem([0xFF, 0xD8, 0xFF, 0xE0, 0, 20, .. new byte[18], 0xFF, 0xDA, 0, 2]));
        // A length of zero must not loop for ever, and without a picture it is no JPEG.
        Assert.NotNull(PaperPhoto.Problem([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0]));
    }

    [Theory]
    [InlineData("""{"day":"2026-08-03","ticked":[],"unsureBoxes":[],"unreadable":[]}""", "day=2026-08-03", "")]
    [InlineData("""{"day":"2025-08-03","ticked":[],"unsureBoxes":[],"unreadable":[]}""", "", "day")] // outside the paper period
    [InlineData("""{"day":"2026-02-30","ticked":[],"unsureBoxes":[],"unreadable":[]}""", "", "day")]
    [InlineData("""{"examinedAt":"24:10","ticked":[],"unsureBoxes":[],"unreadable":[]}""", "", "examinedAt")]
    [InlineData("""{"age":9,"ticked":[],"unsureBoxes":[],"unreadable":[]}""", "", "age")] // years or months?
    [InlineData("""{"temperature":98.6,"temperatureUnit":"C","ticked":[],"unsureBoxes":[],"unreadable":[]}""", "", "temperature")]
    [InlineData("""{"temperature":98.6,"temperatureUnit":"F","ticked":[],"unsureBoxes":[],"unreadable":[]}""", "temperature=98.6F", "")]
    [InlineData("""{"spo2":93,"ticked":[],"unsureBoxes":[],"unreadable":["spo2"]}""", "", "spo2")] // doubt wins
    public void Code_refuses_what_the_schema_cannot_judge(string answer, string proposals, string unreadable)
    {
        var reply = Read(answer);
        Assert.Equal((proposals, unreadable), (string.Join(' ', reply.Proposals.Select(p => $"{p.Field}={p.Value}{p.Unit}")), string.Join(',', reply.Unreadable)));
    }

    [Fact]
    public void A_box_in_doubt_is_not_ticked()
    {
        var reply = Read("""{"ticked":["chest_pain","fever","fever"],"unsureBoxes":["chest_pain"],"unreadable":[]}""");
        Assert.Equal(("fever", "chest_pain"), (string.Join(',', reply.Boxes), string.Join(',', reply.UnsureBoxes)));
    }

    [Fact]
    public void The_answer_has_exactly_the_boxes_and_fields_of_the_form_and_no_zone()
    {
        using var stream = typeof(IAiGateway).Assembly.GetManifestResourceStream("Prompts/paper-photo/v1.schema.json")!;
        var fields = JsonNode.Parse(stream)!["properties"]!.AsObject();
        Assert.Equal(FormItems.All.Order(StringComparer.Ordinal), fields["ticked"]!["items"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal([.. PaperPhoto.Fields, "ageUnit", "temperatureUnit", "ticked", "unsureBoxes", "unreadable"], fields.Select(f => f.Key).OrderBy(k => Array.IndexOf([.. PaperPhoto.Fields, "ageUnit", "temperatureUnit", "ticked", "unsureBoxes", "unreadable"], k)));
    }

    private static PhotoReply Read(string answer) => PaperPhoto.Reply(
        new AiResult(Guid.NewGuid(), AiFeatures.PaperPhoto, AiOutcome.Suggested, JsonNode.Parse(answer)!.AsObject(), null, null), day => day.Year == 2026);

    private static byte[] Example(int n) => File.ReadAllBytes(Path.Combine(RepositoryRoot(), "web", "public", "paper-examples", $"example-{n}.jpg"));

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "compose.yaml")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }

    private static string Show(JsonElement reply) => string.Join(' ', reply.GetProperty("proposals").EnumerateArray().Select(v => $"{v.GetProperty("field")}={v.GetProperty("value")}{v.GetProperty("unit")}"));

    private static string Join(JsonElement reply, string list) => string.Join(',', reply.GetProperty(list).EnumerateArray().Select(v => v.GetString()));

    private async Task<Browser> StaffAsync(string role, string mode = "Replay", bool on = true, bool photos = true)
    {
        var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = mode, ["Ai:FeaturesOnByDefault"] = on ? "true" : "false", ["Ai:PaperPhotos"] = photos ? "true" : "false" });
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk", api);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync(role, SessionEnvironment.Site1)))).StatusCode);
        return browser;
    }
}
