using System.Text.Json;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>
/// A time sent with any offset is read as the same instant in UTC: PostgreSQL <c>timestamptz</c> (Npgsql) takes only offset 0,
/// so a device in India sending <c>+05:30</c> must not fail the request, and the instant must not move.
/// </summary>
public sealed class UtcTimeConverterTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new UtcDateTimeOffsetConverter() } };

    private sealed record Body(DateTimeOffset At, DateTimeOffset? Maybe);

    [Theory]
    [InlineData("2026-12-10T09:15:00+05:30", "2026-12-10T03:45:00Z")]
    [InlineData("2026-12-10T09:15:00-04:00", "2026-12-10T13:15:00Z")]
    [InlineData("2026-12-10T09:15:00Z", "2026-12-10T09:15:00Z")]
    [InlineData("2026-12-10T00:30:00.123+05:30", "2026-12-09T19:00:00.123Z")]
    public void Any_offset_is_read_as_the_same_instant_in_utc(string sent, string utc)
    {
        var expected = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture);

        var body = JsonSerializer.Deserialize<Body>($$"""{"at": "{{sent}}", "maybe": "{{sent}}"}""", Options)!;

        Assert.Equal(TimeSpan.Zero, body.At.Offset);
        Assert.Equal(expected.UtcTicks, body.At.UtcTicks);
        Assert.Equal(TimeSpan.Zero, body.Maybe!.Value.Offset);
        Assert.Equal(expected.UtcTicks, body.Maybe.Value.UtcTicks);
    }

    [Fact]
    public void A_null_or_missing_optional_time_stays_null()
    {
        Assert.Null(JsonSerializer.Deserialize<Body>("""{"at": "2026-12-10T09:15:00Z", "maybe": null}""", Options)!.Maybe);
        Assert.Null(JsonSerializer.Deserialize<Body>("""{"at": "2026-12-10T09:15:00Z"}""", Options)!.Maybe);
    }

    [Fact]
    public void A_time_that_is_not_a_time_is_still_rejected()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Body>("""{"at": "yesterday"}""", Options));
    }

    [Fact]
    public void Writing_a_time_is_unchanged()
    {
        var at = new DateTimeOffset(2026, 12, 10, 3, 45, 0, TimeSpan.Zero);

        Assert.Equal(JsonSerializer.Serialize(at, JsonSerializerOptions.Web), JsonSerializer.Serialize(at, Options));
    }
}
