using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Modules.Trial.Internal;

/// <summary>
/// The public page's figures (ADR 0050): totals without sign-in. It takes no input and reads only the daily totals, which hold no
/// patient field. Whole weeks that ended at least <see cref="Late"/> days ago; a hospital's week under <see cref="Fewest"/> arrivals
/// gives no figure, the rest is rounded first and added up after, so no total minus its parts gives a hidden count.
/// No waiting time at all: read over the months of the study, even one for all hospitals together shows its result early.
/// </summary>
internal sealed class PublicFigures(IServiceScopeFactory scopes, TimeProvider time, ILogger<PublicFigures> logger)
{
    public const int Weeks = 12;
    public const int Late = 7;
    public const int Fewest = 10;
    public const int RoundedTo = 10;
    private static readonly TimeSpan Kept = TimeSpan.FromHours(1);

    private const string Read = """
        select s.code, s.name, date_trunc('week', t.day)::date, coalesce(sum(t.arrivals), 0)::int, coalesce(bool_or(t.is_synthetic), false)
          from trial.site s left join trial.site_day_summary t on t.site_id = s.id and t.day between $1 and $2
         group by s.code, s.name, 3 order by s.code, 3
        """;

    /// <summary>A reader waits this long at most, and the database works this long at most.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AfterAFailure = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OldestShown = TimeSpan.FromDays(1);
    private readonly Lock _door = new();
    private volatile Answer? _answer;
    private Task? _running;
    private DateTimeOffset _notBefore;

    public static void Map(IEndpointRouteBuilder app)
    {
        // Not mapped at all unless somebody decided to publish.
        if (app.ServiceProvider.GetRequiredService<IConfiguration>().GetValue("PublicFigures:Enabled", false))
        {
            app.MapGet("/api/v1/public/figures", GetAsync).WithoutSession().MayBeKept();
        }
    }

    private static async Task<IResult> GetAsync(HttpContext context, RateLimits limits, PublicFigures figures, CancellationToken cancel)
    {
        if (!limits.TryAcquire("public:" + RateLimits.Network(context.Connection.RemoteIpAddress), limits.PublicPerMinute, out var retry))
        {
            context.Response.Headers.RetryAfter = retry.ToString();
            return Problems.Result(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many requests");
        }

        return await figures.LatestAsync(cancel) is { } answer
            ? TypedResults.Ok(answer)
            : Problems.Result(StatusCodes.Status503ServiceUnavailable, "figures_unavailable", "The figures cannot be read now");
    }

    /// <summary>
    /// The answer of this hour. One reader starts the computation and all wait for it; it goes on when they leave. When it fails
    /// or is slow they get the last answer, up to a day old, and nobody tries again for half a minute.
    /// </summary>
    private async Task<Answer?> LatestAsync(CancellationToken cancel)
    {
        if (Aged(Kept) is { } fresh)
        {
            return fresh;
        }

        Task? running;
        lock (_door)
        {
            running = _running ??= Aged(Kept) is null && time.GetUtcNow() >= _notBefore ? Task.Run(RefreshAsync, CancellationToken.None) : null;
        }

        if (running is not null)
        {
            await Task.WhenAny(running, Task.Delay(Patience, cancel));
            cancel.ThrowIfCancellationRequested();
        }

        return Aged(OldestShown);
    }

    private Answer? Aged(TimeSpan most) => _answer is { } answer && time.GetUtcNow() - answer.ComputedAt < most ? answer : null;

    private async Task RefreshAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(Patience);
            _answer = await ComputeAsync(limit.Token);
        }
        catch (Exception e)
        {
            // Type only: a database message can quote a value.
            logger.LogError("Public figures failed: {ExceptionType}", e.GetType().Name);
            lock (_door)
            {
                _notBefore = time.GetUtcNow() + AfterAFailure;
            }
        }
        finally
        {
            lock (_door)
            {
                _running = null;
            }
        }
    }

    private async Task<Answer> ComputeAsync(CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.ToOffset(NightlyTotals.Ist).DateTime);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var to = monday.AddDays(-Late - 1);
        var from = to.AddDays(1 - (7 * Weeks));

        List<(string Code, string Name, DateOnly? Week, int Arrivals, bool Synthetic)> rows = [];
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
                        reader.GetInt32(3), reader.GetBoolean(4)));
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
        return new Answer(rows.Any(r => r.Synthetic), now, from, to, Fewest, RoundedTo, Sum(total.Select(w => w.Arrivals)), total, sites);
    }

    private static int Round(int count) => (int)Math.Round((double)count / RoundedTo, MidpointRounding.AwayFromZero) * RoundedTo;

    /// <summary>The sum of the figures shown; no figure when none is shown.</summary>
    private static int? Sum(IEnumerable<int?> shown) => shown.Where(n => n is not null).ToList() is { Count: > 0 } some ? some.Sum() : null;

    internal sealed record Week(DateOnly StartsOn, int? Arrivals, int Hospitals);

    internal sealed record SiteFigures(string Code, string Name, int? Arrivals, IReadOnlyList<int?> Weeks);

    internal sealed record Answer(bool IsDemo, DateTimeOffset ComputedAt, DateOnly From, DateOnly To, int HiddenBelow, int RoundedTo,
        int? Arrivals, IReadOnlyList<Week> Weeks, IReadOnlyList<SiteFigures> Sites);
}
