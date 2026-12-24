using TriageHub.Modules.Ai.Data;

namespace TriageHub.Ai.Tests.Data;

/// <summary>Small-number suppression (ADR 0032): a count of 1–4 patients, and every measure in a group that small, is hidden.</summary>
public class SmallCellsTests
{
    private static readonly string[] Columns = ["shift", "pilot_week", "patients", "red", "median_minutes", "share"];

    [Fact]
    public void Drops_a_group_of_fewer_than_five_patients_whole()
    {
        object?[][] rows = [["night", 12, 4L, 0L, 6.5, 0.25m], ["day", 12, 40L, 9L, 4.5, 0.5m]];

        var result = SmallCells.Suppress(Columns, rows, readsPatients: true);

        Assert.Equal(["day", 12, 40L, 9L, 4.5, 0.5m], Assert.Single(result.Rows));
        Assert.Equal(1, result.HiddenRows);
    }

    [Fact]
    public void A_huge_whole_number_is_not_a_crash() =>
        Assert.Equal(100000000000000000000000m, SmallCells.Suppress(["patients", "big"], [[9L, 100000000000000000000000m]], true).Rows[0][1]);

    [Fact]
    public void Hides_a_count_of_one_to_four_in_a_large_group_but_keeps_zero_and_labels()
    {
        object?[][] rows = [["day", 3, 120L, 3L, 4.5, 0.05m], ["evening", 2, 98L, 0L, 5.0, 3m]];

        var result = SmallCells.Suppress(Columns, rows, readsPatients: true);

        Assert.Equal(new object?[] { "day", 3, 120L, SmallCells.Hidden, 4.5, 0.05m }, result.Rows[0]);
        Assert.Equal(new object?[] { "evening", 2, 98L, 0L, 5.0, SmallCells.Hidden }, result.Rows[1]); // 3 as a whole-number decimal is a count cast to numeric
        Assert.Equal(2, result.HiddenCells);
    }

    [Theory]
    [InlineData("share", 0.075, true)] // 3 of 40
    [InlineData("share", 0.125, false)] // 5 of 40
    [InlineData("percent", 7.5, true)]
    [InlineData("percent", 12.5, false)]
    [InlineData("rate", 7.5, true)] // a percentage under another name
    [InlineData("percent", 0.5, false)] // 20 of 40, written as a share
    [InlineData("share", 1.0, false)] // all 40
    [InlineData("night_coverage", 1.0, false)]
    [InlineData("percent", 100.0, false)]
    [InlineData("median", 4.6, false)] // minutes, not a share
    [InlineData("average", 4.0, false)]
    [InlineData("red", 3.0, true)] // count(*) * 1.0
    [InlineData("red", -3.0, true)]
    public void Hides_a_small_count_written_as_a_share_or_through_arithmetic(string column, double value, bool hidden)
    {
        foreach (var cell in column == "red" ? new object[] { (decimal)value + 0.0m } : [(decimal)value + 0.0m, value])
        {
            Assert.Equal(hidden, SmallCells.Suppress(["patients", column], [[40L, cell]], true).Rows[0][1] is SmallCells.Hidden);
        }
    }

    [Fact]
    public void A_count_is_a_count_whatever_its_column_is_called() =>
        Assert.Equal(SmallCells.Hidden, SmallCells.Suppress(["patients", "share"], [[1000L, 3L]], true).Rows[0][1]);

    [Fact]
    public void Leaves_views_without_patients_alone()
    {
        object?[][] rows = [["wifi_outage", 1L]];

        var result = SmallCells.Suppress(["kind", "incidents"], rows, readsPatients: false);

        Assert.Equal(1L, result.Rows[0][1]);
        Assert.Equal(0, result.HiddenCells);
    }
}
