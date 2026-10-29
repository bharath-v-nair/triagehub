using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace TriageHub.Synthetic;

/// <summary>
/// SplitMix64: a tiny generator whose output depends only on its seed, never on the .NET version or the platform.
/// <see cref="For"/> derives an independent stream per name (site and hour, pool category). The same seed and window give the
/// same data; a different window (another <c>--now</c>) gives different arrivals.
/// </summary>
public sealed class Rng(ulong state)
{
    private ulong _state = state;

    public static Rng For(ulong seed, string name) =>
        new(BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{seed}:{name}")))));

    public ulong NextUInt64()
    {
        var z = _state += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform in [0, 1).</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>Uniform integer in [min, max].</summary>
    public int Between(int min, int max) => min + (int)(NextUInt64() % (ulong)(max - min + 1));

    public bool Chance(double p) => NextDouble() < p;

    public T Pick<T>(IReadOnlyList<T> items) => items[(int)(NextUInt64() % (ulong)items.Count)];

    public string Weighted(IReadOnlyList<(string Key, double Weight)> mix)
    {
        var x = NextDouble() * mix.Sum(m => m.Weight);
        foreach (var (key, weight) in mix)
        {
            if ((x -= weight) < 0)
            {
                return key;
            }
        }

        return mix[^1].Key;
    }

    /// <summary>The median times a log-normal factor with the given spread (sigma).</summary>
    public double LogNormal(double median, double spread) =>
        median * Math.Exp(spread * Math.Sqrt(-2 * Math.Log(1 - NextDouble())) * Math.Cos(2 * Math.PI * NextDouble()));

    /// <summary>Knuth's method; the expected counts per site-hour are small.</summary>
    public int Poisson(double mean)
    {
        var (limit, k, p) = (Math.Exp(-mean), 0, 1.0);
        while ((p *= NextDouble()) > limit)
        {
            k++;
        }

        return k;
    }

    /// <summary>A UUIDv7 for the given time: the same shape as the server's ids, sortable by time.</summary>
    public Guid NewId(DateTimeOffset at)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], NextUInt64());
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[..8], NextUInt64());
        var ms = at.ToUnixTimeMilliseconds();
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(ms >> (8 * (5 - i)));
        }

        bytes[6] = (byte)(0x70 | (bytes[6] & 0x0F));
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));
        return new Guid(bytes, bigEndian: true);
    }
}
