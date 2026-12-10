using System.Text.Json;
using System.Text.Json.Serialization;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Reads every incoming time as the same instant in UTC. PostgreSQL <c>timestamptz</c> (Npgsql) accepts only offset 0, and a
/// device in India may send <c>+05:30</c>: 09:15+05:30 is read as 03:45Z, so the stored instant never moves. Also applies to
/// <c>DateTimeOffset?</c>. Writing is unchanged.
/// </summary>
public sealed class UtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTimeOffset().ToUniversalTime();

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
