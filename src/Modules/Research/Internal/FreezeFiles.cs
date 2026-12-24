using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TriageHub.Modules.Research.Internal;

/// <summary>One file of a freeze: the size and hash are of the file a person gets, the content is stored compressed.</summary>
internal sealed record FreezeFile(string Name, int? Rows, int Bytes, string Sha256, byte[] Content)
{
    public static FreezeFile Of(string name, string text)
    {
        using var writer = new FreezeFileWriter();
        writer.Text(text);
        return writer.Done(name, null);
    }

    public static FreezeFile Table(string name, IEnumerable<string> header, IEnumerable<IEnumerable<string?>> rows)
    {
        using var writer = new FreezeFileWriter();
        writer.Row(header);
        var count = 0;
        foreach (var row in rows)
        {
            writer.Row(row);
            count++;
        }

        return writer.Done(name, count);
    }

    /// <summary>False when the stored bytes no longer give the hash: such a file must not reach an analysis.</summary>
    public static bool Matches(byte[] content, string sha256)
    {
        try
        {
            using var plain = Plain(content);
            return Convert.ToHexStringLower(SHA256.HashData(plain)) == sha256;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public static Stream Plain(byte[] content) => new GZipStream(new MemoryStream(content), CompressionMode.Decompress);
}

/// <summary>
/// Writes a file straight into its compressed form, and counts and hashes it on the way: the visits of the whole trial never stand
/// in memory as text (the hosted API has 192 MB). Tables are comma-separated (RFC 4180); an empty cell is a missing value.
/// </summary>
internal sealed class FreezeFileWriter : IDisposable
{
    private static readonly char[] Special = [',', '"', '\r', '\n'];

    private readonly MemoryStream _compressed = new();
    private readonly GZipStream _gzip;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private int _bytes;

    public FreezeFileWriter() => _gzip = new GZipStream(_compressed, CompressionLevel.Optimal, leaveOpen: true);

    public void Text(string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        _hash.AppendData(plain);
        _gzip.Write(plain);
        _bytes += plain.Length;
    }

    public void Row(IEnumerable<string?> cells) => Text(string.Join(',', cells.Select(Cell)) + "\r\n");

    public FreezeFile Done(string name, int? rows)
    {
        _gzip.Dispose();
        return new(name, rows, _bytes, Convert.ToHexStringLower(_hash.GetHashAndReset()), _compressed.ToArray());
    }

    public void Dispose()
    {
        _gzip.Dispose();
        _compressed.Dispose();
        _hash.Dispose();
    }

    private static string Cell(string? value) =>
        value is null ? "" : value.IndexOfAny(Special) < 0 ? value : $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}

/// <summary>
/// Whose age band a freeze leaves out (ADR 0033, "Small groups"): everybody in a group of sex and age band with too few people, on
/// all their visits. A birthday puts one person in two groups, and the band left on one visit would tell the other. Taking a person
/// out can make another group too small, so it goes on until no small group is left.
/// </summary>
internal static class SmallGroups
{
    public static HashSet<Guid> People(IEnumerable<(Guid Person, string? Sex, string Band)> visits, int fewest)
    {
        var groups = new Dictionary<(string?, string), HashSet<Guid>>();
        foreach (var (person, sex, band) in visits)
        {
            if (!groups.TryGetValue((sex, band), out var people))
            {
                groups[(sex, band)] = people = [];
            }

            people.Add(person);
        }

        var hidden = new HashSet<Guid>();
        while (groups.Values.FirstOrDefault(g => g.Count > 0 && g.Count < fewest) is { } small)
        {
            hidden.UnionWith(small);
            foreach (var people in groups.Values)
            {
                people.ExceptWith(hidden);
            }
        }

        return hidden;
    }
}
