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
                if (row[c] is not long && IsRatio(columns[c]) ? SmallShare(columns[c], copy[c], n) : Small(columns[c], copy[c]) || SmallShare(columns[c], copy[c], n))
                {
                    copy[c] = Hidden;
                    cells++;
                }
            }

            shown.Add(copy);
        }

        return new(shown, cells, rows.Count - shown.Count);
    }

    private static readonly string[] Ratios = ["share", "rate", "percent", "pct", "coverage", "completeness"];
    private static readonly string[] Measures = ["average", "avg", "mean", "median", "minutes"];

    private static bool IsRatio(string column) => Ratios.Any(r => column.Contains(r, StringComparison.Ordinal));

    // A whole number with decimals (4.0) is a count that went through arithmetic, unless its column names a measure.
    private static bool Small(string column, object? value) => value switch
    {
        long l => l is > -Threshold and < Threshold and not 0,
        decimal d => d is > -Threshold and < Threshold and not 0 && d == decimal.Truncate(d)
            && (d.Scale == 0 || !Measures.Any(m => column.Contains(m, StringComparison.Ordinal))),
        _ => false,
    };

    // Whether a share or a percentage of the row's patients gives back a count of 1-4. A ratio above 1 is a percentage; a
    // column that says percent may also hold one below 1. Another measure below 1 is read as a share; 4.6 minutes is not one.
    private static bool SmallShare(string column, object? value, long patients)
    {
        var ratio = value switch { decimal m => (double)m, double f => f, long l => l, _ => 0 };
        var percent = column.Contains("percent", StringComparison.Ordinal) || column.Contains("pct", StringComparison.Ordinal);
        return ratio > 0 && (ratio <= 1
            ? Few(ratio * patients) || percent && ratio * patients / 100 >= 0.5 && Few(ratio * patients / 100)
            : IsRatio(column) && Few(ratio * patients / 100));

        static bool Few(double count) => count < Threshold - 0.5;
    }
}
