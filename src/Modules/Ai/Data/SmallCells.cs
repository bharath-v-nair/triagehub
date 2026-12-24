namespace TriageHub.Modules.Ai.Data;

/// <param name="Rows">The rows as shown: a hidden cell holds <see cref="SmallCells.Hidden"/>.</param>
/// <param name="HiddenRows">Groups of fewer than 5 patients, left out whole.</param>
internal sealed record SuppressedRows(IReadOnlyList<object?[]> Rows, int HiddenCells, int HiddenRows);

/// <summary>
/// Small-number suppression on a result over patient rows (ADR 0032). A row whose <c>patients</c> is under 5 is left out
/// whole, labels too, because a label can single out the person behind it. In the rows shown, any other count of 1–4 is
/// "&lt;5". A count is a 64-bit integer (what <c>count</c> and <c>sum</c> return; the views' own numbers are 32-bit) or a
/// whole-number decimal (a count cast to numeric or multiplied); a share of the row's patients that gives such a count
/// back (0.075 of 40) is hidden too. Hiding a rounded measure or an <c>extract</c> that happens to be a
/// small whole number costs a little, never privacy.
/// </summary>
internal static class SmallCells
{
    public const int Threshold = 5;
    public const string Hidden = "<5";
    public const string PatientsColumn = "patients";

    public static SuppressedRows Suppress(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows, bool readsPatients)
    {
        if (!readsPatients)
        {
            return new(rows, 0, 0);
        }

        // Exactly one column may claim to be the patients count; with two, neither is trusted and every row is hidden.
        var patients = columns.Count(c => c == PatientsColumn) == 1 ? columns.ToList().IndexOf(PatientsColumn) : -1;
        var cells = 0;
        var shown = new List<object?[]>(rows.Count);
        foreach (var row in rows)
        {
            if (patients < 0 || row[patients] is not long n || n < Threshold)
            {
                continue; // no patients count (the guard requires one) or a small group: the row is not shown
            }

            var copy = (object?[])row.Clone();
            for (var c = 0; c < copy.Length; c++)
            {
                if (Small(copy[c]) || SmallShare(columns[c], copy[c], n))
                {
                    copy[c] = Hidden;
                    cells++;
                }
            }

            shown.Add(copy);
        }

        return new(shown, cells, rows.Count - shown.Count);
    }

    private static bool Small(object? value) => value switch
    {
        long l => l is > -Threshold and < Threshold and not 0,
        decimal d => d == decimal.Truncate(d) && d is > -Threshold and < Threshold and not 0,
        _ => false,
    };

    // A measure below 1 is read as a share; a percentage only when its column says so, or 4.6 minutes would be one too.
    private static bool SmallShare(string column, object? value, long patients)
    {
        var share = value switch { decimal m => (double)m, double f => f, _ => 0 };
        share = column.Contains("percent", StringComparison.Ordinal) || column.Contains("pct", StringComparison.Ordinal) ? share / 100 : share;
        return share is > 0 and < 1 && share * patients < Threshold - 0.5;
    }
}
