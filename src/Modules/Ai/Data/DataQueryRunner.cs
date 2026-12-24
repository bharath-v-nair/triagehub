using Npgsql;

namespace TriageHub.Modules.Ai.Data;

/// <param name="More">The query had more than <see cref="DataQueryRunner.MaxRows"/> rows; only the first ones are here.</param>
internal sealed record DataResult(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, bool More, int HiddenCells, int HiddenRows);

/// <summary>
/// Runs a query the guard allowed (ADR 0032, layers 3-5): as the read-only analyst role, in a read-only transaction with a
/// 5-second limit and one site's scope, wrapped in a row limit; then hides small groups. It always rolls back. The data
/// source (the analyst pool) belongs to the caller. Rows come in the order the query asks for; without an order by, the
/// first 200 are whichever the database returns first.
/// </summary>
internal sealed class DataQueryRunner(NpgsqlDataSource analyst)
{
    public const int MaxRows = 200;

    public async Task<DataResult> RunAsync(SqlCheck check, Guid siteId, CancellationToken ct)
    {
        var sql = SqlGuard.Wrap(check, MaxRows); // throws for a blocked query: it never reaches the database
        await using var connection = await analyst.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await PrepareAsync(connection, transaction, siteId, ct);

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(ct))
        {
            var row = new object?[reader.FieldCount];
            reader.GetValues(row!);
            rows.Add([.. row.Select(v => v is DBNull ? null : v)]);
        }

        await reader.CloseAsync();
        await transaction.RollbackAsync(ct);

        var more = rows.Count > MaxRows;
        var shown = SmallCells.Suppress(columns, more ? rows.GetRange(0, MaxRows) : rows, check.Views.Contains($"{SqlGuard.Schema}.{SqlGuard.PatientView}"));
        return new(columns, shown.Rows, more, shown.HiddenCells, shown.HiddenRows);
    }

    /// <summary>Read only, 5 s per statement, one site's rows (row-level security), all for this transaction only.</summary>
    public static async Task PrepareAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid siteId, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(connection, transaction)
        {
            BatchCommands =
            {
                new("set transaction read only"),
                new("set local statement_timeout = '5s'"),
                new("set local search_path = analytics"), // the guard also takes a view's name without its schema
                new("set local timezone = 'Asia/Kolkata'"), // a day or an hour in a query is the hospital's, not UTC's
                new("select set_config('app.scope', 'site', true), set_config('app.site_id', $1, true)") { Parameters = { new() { Value = siteId.ToString() } } },
            },
        };
        await batch.ExecuteNonQueryAsync(ct);
    }
}
