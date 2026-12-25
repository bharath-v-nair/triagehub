using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// The public page's figures (ADR 0050): totals without sign-in. It takes no input and reads only the daily totals, which hold no
/// patient field. Whole weeks that ended at least <see cref="Late"/> days ago; a hospital's week under <see cref="Fewest"/> arrivals
/// gives no figure, the rest is rounded first and added up after, so no total minus its parts gives a hidden count. The waiting
/// time is for all hospitals together: by hospital or study phase it would be an early result of the trial.
/// </summary>
internal sealed class PublicFigures(IServiceScopeFactory scopes, TimeProvider time)
{
    public const int Weeks = 12;
    public const int Late = 7;
    public const int Fewest = 10;
    public const int RoundedTo = 10;
    public const int FewestTriaged = 100;
    private static readonly TimeSpan Kept = TimeSpan.FromHours(1);

    private const string Read = """
        select s.code, s.name, d.week, coalesce(d.arrivals, 0)::int, coalesce(d.synthetic, false), d.minutes
          from trial.site s
          left join lateral (
            select date_trunc('week', t.day)::date as week, sum(t.arrivals) as arrivals, bool_or(t.is_synthetic) as synthetic,
                   (select array_agg(m.n order by m.i) from (
                      select u.i, sum(u.n)::int as n from trial.site_day_summary h cross join unnest(h.door_to_triage_minutes) with ordinality u(n, i)
                       where h.site_id = s.id and date_trunc('week', h.day) = date_trunc('week', min(t.day)) group by u.i) m) as minutes
              from trial.site_day_summary t where t.site_id = s.id and t.day between $1 and $2 group by date_trunc('week', t.day)) d on true
         order by s.code, d.week
        """;

    private readonly SemaphoreSlim _one = new(1, 1);
    private volatile Answer? _answer;

    public static void Map(IEndpointRouteBuilder api)
    {
        // Not mapped at all unless somebody decided to publish.
        if (api.ServiceProvider.GetRequiredService<IConfiguration>().GetValue("PublicFigures:Enabled", false))
        {
            api.MapGet("/public/figures", GetAsync).WithoutSession().MayBeKept();
        }
    }

    private static async Task<IResult> GetAsync(HttpContext context, RateLimits limits, PublicFigures figures, CancellationToken cancel)
    {
        if (!limits.TryAcquire("public:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"), limits.PublicPerMinute, out var retry))
        {
            context.Response.Headers.RetryAfter = retry.ToString();
            return Problems.Result(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many requests");
        }

        return TypedResults.Ok(await figures.LatestAsync(cancel));
    }

    private async Task<Answer> LatestAsync(CancellationToken cancel)
    {
        if (Fresh() is { } fresh)
        {
            return fresh;
        }

        // One caller computes, the others wait for its answer.
        await _one.WaitAsync(cancel);
        try
        {
            return Fresh() ?? (_answer = await ComputeAsync(cancel));
        }
        finally
        {
            _one.Release();
        }
    }

    private Answer? Fresh() => _answer is { } answer && time.GetUtcNow() - answer.ComputedAt < Kept ? answer : null;

    private async Task<Answer> ComputeAsync(CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.ToOffset(NightlyTotals.Ist).DateTime);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var to = monday.AddDays(-Late - 1);
        var from = to.AddDays(1 - (7 * Weeks));

        List<(string Code, string Name, DateOnly? Week, int Arrivals, bool Synthetic, int[] Minutes)> rows = [];
        await using (var scope = scopes.CreateAsyncScope())
        {
            var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
            await transaction.BeginSystemAsync(cancel);
            await using (var command = transaction.CreateCommand(Read, from, to))
            {
                await using var reader = await command.ExecuteReaderAsync(cancel);
                while (await reader.ReadAsync(cancel))
                {
                    rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<DateOnly>(2),
                        reader.GetInt32(3), reader.GetBoolean(4), reader.IsDBNull(5) ? [] : reader.GetFieldValue<int[]>(5)));
                }
            }

            await transaction.CommitAsync(cancel);
        }

        var starts = Enumerable.Range(0, Weeks).Select(w => from.AddDays(7 * w)).ToList();
        var shown = rows.Where(r => r.Week is not null && r.Arrivals >= Fewest).ToList();
        var sites = rows.Select(r => (r.Code, r.Name)).Distinct().Select(site =>
        {
            var weeks = starts.Select(w => shown.Where(r => r.Code == site.Code && r.Week == w).Select(r => (int?)Round(r.Arrivals)).SingleOrDefault()).ToList();
            return new SiteFigures(site.Code, site.Name, Sum(weeks), weeks);
        }).ToList();
        var total = starts.Select((start, w) => new Week(start, Sum(sites.Select(s => s.Weeks[w])), sites.Count(s => s.Weeks[w] is not null))).ToList();
        var minutes = shown.Select(r => r.Minutes).ToList();
        return new Answer(rows.Any(r => r.Synthetic), now, from, to, Fewest, RoundedTo, Sum(total.Select(w => w.Arrivals)),
            minutes.Sum(m => m.Sum()) >= FewestTriaged ? MinuteHistogram.Median(minutes) : null, total, sites);
    }

    private static int Round(int count) => (int)Math.Round((double)count / RoundedTo, MidpointRounding.AwayFromZero) * RoundedTo;

    /// <summary>The sum of the figures shown; no figure when none is shown.</summary>
    private static int? Sum(IEnumerable<int?> shown) => shown.Where(n => n is not null).ToList() is { Count: > 0 } some ? some.Sum() : null;

    internal sealed record Week(DateOnly StartsOn, int? Arrivals, int Hospitals);

    internal sealed record SiteFigures(string Code, string Name, int? Arrivals, IReadOnlyList<int?> Weeks);

    internal sealed record Answer(bool IsDemo, DateTimeOffset ComputedAt, DateOnly From, DateOnly To, int HiddenBelow, int RoundedTo,
        int? Arrivals, int? MedianMinutesToTriage, IReadOnlyList<Week> Weeks, IReadOnlyList<SiteFigures> Sites);
}
