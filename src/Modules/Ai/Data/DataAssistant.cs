using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;
using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Modules.Ai.Data;

/// <summary>A drafted query for the person to read. Only a reply with outcome <c>drafted</c> has SQL and can be run.</summary>
/// <param name="DraftId">What <c>run</c> takes: the server runs the SQL it stored, never SQL the browser sends.</param>
/// <param name="Explanation">The model's one sentence about the query; the SQL is what counts.</param>
/// <param name="Message">The server's fixed text for every other outcome.</param>
internal sealed record DataDraft(Guid DraftId, string Outcome, string? Sql, string? Explanation, string? Message);

/// <param name="Rows">Numbers, text, true/false or null; dates and times are India-time text; "&lt;5" is a hidden count.</param>
/// <param name="Ordered">False when the query has no order by: the rows then have no fixed order.</param>
/// <param name="More">There were more than 200 rows; only the first are here.</param>
internal sealed record DataRun(
    string Outcome, IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, bool Ordered, bool More, int HiddenCells, int HiddenRows, string? Message);

/// <param name="Message">Why it is not available; null when it is.</param>
internal sealed record DataStatus(bool Available, string? Message);

/// <param name="Report">Null unless the outcome is <c>ran</c>.</param>
internal sealed record DataReport(string Outcome, PilotWeekReport? Report, string? Message);

internal static class DataOutcomes
{
    public const string Drafted = "drafted";
    public const string CannotAnswer = "cannot_answer";
    public const string NoSafeQuery = "no_safe_query";
    public const string Ran = "ran";
    public const string Empty = "empty";
    public const string Timeout = "timeout";
    public const string Failed = "failed";
    public const string Unavailable = "unavailable";
    public const string Off = "off";
    public const string OverBudget = "over_budget";
}

/// <summary>The server's words: the model never writes an error.</summary>
internal static class DataMessages
{
    public const string CannotAnswer = "The pilot data cannot answer this. Ask about arrivals, zones, times, incidents or protocol questions.";
    public const string NoSafeQuery = "No safe query for this question. Ask it in other words.";
    public const string Unavailable = "The data assistant is unavailable. The weekly report may still work.";
    public const string NotAvailable = "Pilot data is not available on this server. The rest of TriageHub works as usual.";
    public const string NotReady = "The pilot data is not ready. Try again in a minute.";
    public const string NoModel = "The data assistant is not set up on this server. The weekly report still works.";
    public const string Off = "The data assistant is off at this site. The weekly report still works.";
    public const string OverBudget = "The data assistant has reached today's limit. The weekly report still works.";
    public const string Empty = "No rows to show.";
    public const string FirstHidden = "The first 200 groups had fewer than 5 patients each, so none is shown. Ask for fewer groups.";
    public const string AllHidden = "Every group had fewer than 5 patients, so none is shown.";
    public const string Timeout = "The query took longer than 5 seconds and was stopped. Ask for fewer weeks or groups.";
    public const string Failed = "The database could not run this query. Ask the question in other words.";
    public const string NoReport = "No pilot data for this week.";
    public const string ReportUnavailable = "The report is unavailable. Try again in a minute.";
    public const string InvalidQuestion = "Type a question of up to 300 characters.";
}

/// <summary>
/// "Ask the pilot data" (AI4, ADR 0032). Ask: the gateway drafts SQL, the guard checks it, the draft is stored. Run: the
/// person who asked approves, and the stored SQL runs as the read-only analyst. Each step is one row in the append-only
/// log <c>ai.data_query</c>, written before anything is shown: a result nobody can audit is not returned.
/// </summary>
internal sealed partial class DataAssistant(
    IAiGateway gateway, IFeatureSwitches switches, PromptCatalog prompts, AiOptions options, AiStore store, DatabaseConnections connections,
    IIdGenerator ids, TimeProvider time, ILogger<DataAssistant> log)
{
    public const int MaxQuestionChars = 300;

    /// <summary>Whether this server can read the pilot data at all: without the analyst connection nothing here can work.</summary>
    public DataStatus Status => connections.HasPilot ? new(true, null) : new(false, DataMessages.NotAvailable);

    private string OffMessage => options.KeyMissing ? DataMessages.NoModel : DataMessages.Off;

    public async Task<DataDraft> AskAsync(AiCaller caller, string question, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var prompt = prompts.Active(AiFeatures.DataAssistant);
        if (!connections.HasPilot)
        {
            // No draft could ever run, so no model call is paid for.
            var refused = new LogRow("ask", DataOutcomes.Unavailable, clock) { PromptVersion = prompt.VersionLabel };
            await LogAsync(caller, refused);
            return new(refused.Id, DataOutcomes.Unavailable, null, null, DataMessages.NotAvailable);
        }

        question = ProtocolGuard.CleanQuestion(question); // the marks that frame it as data cannot be typed
        var check = new DraftCheck(question, prompt.Text);
        AiResult result;
        try
        {
            result = await gateway.SuggestAsync(
                new AiRequest(AiFeatures.DataAssistant, question, caller, Check: check.Problems)
                {
                    InputLabel = "Question",
                    RepairHint = "Write a query that follows the rules, or answer cannot_answer.",
                },
                cancellationToken);
        }
        catch (Exception)
        {
            // The person left, or the call log is down: the question is still on record, as unavailable.
            await LogAsync(caller, new LogRow("ask", DataOutcomes.Unavailable, clock) { PromptVersion = prompt.VersionLabel });
            throw;
        }

        var drafted = result.Outcome == AiOutcome.Suggested && result.Fields!["kind"]!.GetValue<string>() == "sql"
            ? SqlGuard.Check(result.Fields["sql"]!.GetValue<string>())
            : null;
        var (outcome, message) = result switch
        {
            { Outcome: AiOutcome.Off } => (DataOutcomes.Off, OffMessage),
            { Outcome: AiOutcome.OverBudget } => (DataOutcomes.OverBudget, DataMessages.OverBudget),
            { Outcome: AiOutcome.Fallback, Failure: AiFailure.Invalid } => (DataOutcomes.NoSafeQuery, DataMessages.NoSafeQuery),
            { Outcome: AiOutcome.Fallback } => (DataOutcomes.Unavailable, DataMessages.Unavailable),
            _ when drafted is null => (DataOutcomes.CannotAnswer, DataMessages.CannotAnswer),
            _ when !drafted.Allowed => (DataOutcomes.NoSafeQuery, DataMessages.NoSafeQuery),
            _ => (DataOutcomes.Drafted, (string?)null),
        };
        var ok = outcome == DataOutcomes.Drafted;
        var row = new LogRow("ask", outcome, clock)
        {
            GuardCode = check.Code,
            Sql = ok ? drafted!.Sql : null, // a blocked draft is not kept: only its code
            Views = ok ? drafted!.Views : [],
            PromptVersion = prompt.VersionLabel,
            CallId = result.CallId,
        };
        await LogAsync(caller, row);
        return new(row.Id, outcome, row.Sql, ok ? result.Fields!["explanation"]!.GetValue<string>() : null, message);
    }

    /// <summary>Runs a stored draft of this person at this site; null when there is none.</summary>
    public async Task<DataRun?> RunAsync(AiCaller caller, Guid draftId, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var sql = await store.RunAsync(caller.SiteId, db => db.Database.SqlQuery<string>($"""
            select sql as "Value" from ai.data_query
             where id = {draftId} and site_id = {caller.SiteId} and staff_id = {caller.StaffId} and step = 'ask' and outcome = 'drafted'
            """).FirstOrDefaultAsync(cancellationToken), cancellationToken);
        if (sql is null)
        {
            return null;
        }

        // Checked again: the switch or the guard may have changed since the draft was written.
        var check = SqlGuard.Check(sql);
        var on = options.Mode != AiMode.Off && await switches.IsOnAsync(caller.SiteId, AiFeatures.DataAssistant, cancellationToken);
        var run = !connections.HasPilot ? Nothing(DataOutcomes.Unavailable, DataMessages.NotAvailable)
            : !on ? Nothing(DataOutcomes.Off, OffMessage)
            : !check.Allowed ? Nothing(DataOutcomes.NoSafeQuery, DataMessages.NoSafeQuery)
            : null;
        if (run is null)
        {
            try
            {
                var data = await new DataQueryRunner(connections.Pilot).RunAsync(check, caller.SiteId, cancellationToken);
                var empty = data.Rows.Count == 0;
                run = new(empty ? DataOutcomes.Empty : DataOutcomes.Ran, data.Columns, [.. data.Rows.Select(r => r.Select(Cell).ToArray())],
                    check.Ordered, data.More, data.HiddenCells, data.HiddenRows,
                    !empty ? null : data.More ? DataMessages.FirstHidden : data.HiddenRows > 0 ? DataMessages.AllHidden : DataMessages.Empty);
            }
            catch (Exception e)
            {
                var (outcome, message) = Failure(e);
                run = Nothing(outcome, message);
            }
        }

        await LogAsync(caller, new LogRow("run", run.Outcome, clock)
        {
            DraftId = draftId,
            GuardCode = check.Code,
            Sql = check.Sql,
            Views = check.Views,
            Rows = run.Rows.Count,
            HiddenCells = run.HiddenCells,
            HiddenRows = run.HiddenRows,
        });
        cancellationToken.ThrowIfCancellationRequested(); // the person left mid-query: logged, nothing to show
        return run;

        static DataRun Nothing(string outcome, string message) => new(outcome, [], [], true, false, 0, 0, message);
    }

    /// <summary>The weekly report: fixed SQL, no model, so it works with AI off or over budget.</summary>
    public async Task<DataReport> ReportAsync(AiCaller caller, int week, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        DataReport report;
        if (!connections.HasPilot)
        {
            report = new(DataOutcomes.Unavailable, null, DataMessages.NotAvailable);
            await LogAsync(caller, new LogRow("report", report.Outcome, clock) { Week = week });
            return report;
        }

        try
        {
            var measures = await PilotReport.RunAsync(new DataQueryRunner(connections.Pilot), caller.SiteId, week, week, cancellationToken);
            report = measures.Arrivals is null ? new(DataOutcomes.Empty, null, DataMessages.NoReport) : new(DataOutcomes.Ran, measures, null);
        }
        catch (Exception e)
        {
            var (outcome, message) = Failure(e);
            report = new(outcome, null, message == DataMessages.NotReady ? message : DataMessages.ReportUnavailable);
        }

        await LogAsync(caller, new LogRow("report", report.Outcome, clock) { Views = ["analytics.incident", "analytics.visit"], Week = week });
        cancellationToken.ThrowIfCancellationRequested();
        return report;
    }

    /// <summary>A fault becomes a message on the screen, so its kind goes to the server log; never its text, which can quote SQL.</summary>
    public void LogFault(Exception e) => LogFault(log, e.GetType().Name, (e as PostgresException)?.SqlState);

    private (string Outcome, string Message) Failure(Exception e)
    {
        LogFault(e);
        return e switch
        {
            PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } => (DataOutcomes.Timeout, DataMessages.Timeout),
            // The hosted demo loads the pilot's database after it starts, and brings its views up to date after a new version.
            PostgresException { SqlState: PostgresErrorCodes.InvalidCatalogName or PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName } =>
                (DataOutcomes.Unavailable, DataMessages.NotReady),
            PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege } => (DataOutcomes.Unavailable, DataMessages.Unavailable),
            PostgresException or InvalidCastException or OverflowException => (DataOutcomes.Failed, DataMessages.Failed),
            _ => (DataOutcomes.Unavailable, DataMessages.Unavailable),
        };
    }

    [LoggerMessage(EventId = 7110, Level = LogLevel.Warning, Message = "Data assistant fault: {ErrorType}, SQLSTATE {SqlState}")]
    private static partial void LogFault(ILogger log, string errorType, string? sqlState);

    /// <summary>A value as the screen shows it. The session's zone is India's, so a timestamp is given in India time.</summary>
    private static object? Cell(object? value) => value switch
    {
        null or string or bool or int or long or short or decimal => value,
        double d => double.IsFinite(d) ? Math.Round(d, 4) : null,
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime { Kind: DateTimeKind.Utc } t => t.AddHours(5.5).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateTime { TimeOfDay.Ticks: 0 } t => t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    // Never cancelled: what was asked or run is on record even when the caller has gone.
    private Task LogAsync(AiCaller caller, LogRow row)
    {
        row.Id = ids.NewId();
        var hash = row.Sql is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(row.Sql)));
        return store.RunAsync(caller.SiteId, db => db.Database.ExecuteSqlAsync($"""
            insert into ai.data_query (id, site_id, staff_id, at, step, draft_id, outcome, guard_code, sql, sql_sha256, views, report_week,
                                       prompt_version, call_id, row_count, hidden_cells, hidden_rows, duration_ms)
            values ({row.Id}, {caller.SiteId}, {caller.StaffId}, {time.GetUtcNow()}, {row.Step}, {row.DraftId}, {row.Outcome}, {row.GuardCode},
                    {row.Sql}, {hash}, {row.Views.ToArray()}, {row.Week}, {row.PromptVersion}, {row.CallId}, {row.Rows}, {row.HiddenCells},
                    {row.HiddenRows}, {(int)row.Clock.ElapsedMilliseconds})
            """, CancellationToken.None), CancellationToken.None);
    }

    private sealed class LogRow(string step, string outcome, Stopwatch clock)
    {
        public Guid Id { get; set; }

        public string Step => step;

        public string Outcome => outcome;

        public Stopwatch Clock => clock;

        public Guid? DraftId { get; init; }

        public string? GuardCode { get; init; }

        public string? Sql { get; init; }

        public IReadOnlyList<string> Views { get; init; } = [];

        public int? Week { get; init; }

        public string? PromptVersion { get; init; }

        public Guid? CallId { get; init; }

        public int? Rows { get; init; }

        public int? HiddenCells { get; init; }

        public int? HiddenRows { get; init; }
    }
}
