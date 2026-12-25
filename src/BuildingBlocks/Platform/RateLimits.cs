using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.BuildingBlocks.Platform;

/// <summary>
/// Fixed one-minute windows (N41, review S21), counted in memory per API instance on the injected clock.
/// Before authentication the only key is the client IP, and only sign-in, resume, enrolment and pairing count against it;
/// after authentication every call counts against its device and its staff member, writes and reads separately.
/// Defaults: 10 attempts per IP, 120 writes and 600 reads per device and per staff member, per minute
/// (<c>RateLimits:IpPerMinute</c>, <c>WritesPerMinute</c>, <c>ReadsPerMinute</c>).
/// </summary>
public sealed class RateLimits(IConfiguration configuration, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, (long Minute, int Count)> _windows = new();
    private long _swept;

    public int IpPerMinute { get; } = configuration.GetValue("RateLimits:IpPerMinute", 10);

    /// <summary>Calls to the public figures from one address: a count of its own, so readers never use up sign-in's (ADR 0050).</summary>
    public int PublicPerMinute { get; } = configuration.GetValue("RateLimits:PublicPerMinute", 60);

    public int WritesPerMinute { get; } = configuration.GetValue("RateLimits:WritesPerMinute", 120);

    public int ReadsPerMinute { get; } = configuration.GetValue("RateLimits:ReadsPerMinute", 600);

    /// <summary>Who is calling, for a page open to anyone: one IPv6 customer owns a whole /64, so its addresses count as one.</summary>
    public static string Network(IPAddress? address) => address switch
    {
        null => "unknown",
        { IsIPv4MappedToIPv6: true } => address.MapToIPv4().ToString(),
        { AddressFamily: AddressFamily.InterNetworkV6 } => Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8)),
        _ => address.ToString(),
    };

    /// <summary>Counts one call; false when the key has used its limit this minute, with the seconds until the next window.</summary>
    public bool TryAcquire(string key, int limit, out int retryAfterSeconds)
    {
        var now = time.GetUtcNow();
        var minute = now.ToUnixTimeSeconds() / 60;
        retryAfterSeconds = (int)(((minute + 1) * 60) - now.ToUnixTimeSeconds());
        // Once a minute at most: keys of this minute cannot go, and the search reads them all.
        if (_windows.Count > 20_000 && Interlocked.Exchange(ref _swept, minute) != minute)
        {
            foreach (var stale in _windows.Where(w => w.Value.Minute < minute).Select(w => w.Key).ToList())
            {
                _windows.TryRemove(stale, out _);
            }
        }

        var window = _windows.AddOrUpdate(key, (minute, 1), (_, old) => old.Minute == minute ? (minute, old.Count + 1) : (minute, 1));
        return window.Count <= limit;
    }

    public static Task RefuseAsync(HttpContext context, int retryAfterSeconds)
    {
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
        return Problems.WriteAsync(context, StatusCodes.Status429TooManyRequests, "rate_limited", "Too many requests");
    }
}

public static class RateLimitMiddleware
{
    /// <summary>The per-IP limit for endpoints marked <see cref="Access.LimitByIp{TBuilder}"/>. The IP is the connection's, or the
    /// forwarded one only when the proxy is trusted (<c>ForwardedHeaders</c> options from <c>Proxies:*</c> settings).</summary>
    public static IApplicationBuilder UseIpRateLimit(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Access.Has(context, Access.Marker.IpLimited))
        {
            var limits = context.RequestServices.GetRequiredService<RateLimits>();
            if (!limits.TryAcquire("ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"), limits.IpPerMinute, out var retry))
            {
                await RateLimits.RefuseAsync(context, retry);
                return;
            }
        }

        await next(context);
    });
}
