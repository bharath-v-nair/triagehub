using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TriageHub.Modules.Research.Internal;

/// <summary>One file of a freeze: the hash is of the file a person gets, the content is stored compressed.</summary>
internal sealed record FreezeFile(string Name, int? Rows, int Bytes, string Sha256, byte[] Content)
{
    public static FreezeFile Of(string name, int? rows, string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
        {
            gzip.Write(plain);
        }

        return new(name, rows, plain.Length, Hash(plain), compressed.ToArray());
    }

    /// <summary>The file as frozen, or null when the stored bytes no longer match the hash: such a file must not reach an analysis.</summary>
    public static byte[]? Open(byte[] content, string sha256)
    {
        using var plain = new MemoryStream();
        try
        {
            using var gzip = new GZipStream(new MemoryStream(content), CompressionMode.Decompress);
            gzip.CopyTo(plain);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        var bytes = plain.ToArray();
        return Hash(bytes) == sha256 ? bytes : null;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

/// <summary>Comma-separated text (RFC 4180) with a header; an empty cell is a missing value.</summary>
internal static class Csv
{
    private static readonly char[] Special = [',', '"', '\r', '\n'];

    public static string Of(IEnumerable<string> header, IEnumerable<IEnumerable<string?>> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows.Prepend(header))
        {
            text.AppendJoin(',', row.Select(Cell)).Append("\r\n");
        }

        return text.ToString();
    }

    private static string Cell(string? value) =>
        value is null ? "" : value.IndexOfAny(Special) < 0 ? value : string.Create(CultureInfo.InvariantCulture, $"\"{value.Replace("\"", "\"\"")}\"");
}
