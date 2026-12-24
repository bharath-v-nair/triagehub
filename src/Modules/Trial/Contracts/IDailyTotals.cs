namespace TriageHub.Modules.Trial.Contracts;

/// <summary>The daily totals of each hospital (<c>trial.site_day_summary</c>), for a job that reads them and needs them complete.</summary>
public interface IDailyTotals
{
    /// <summary>
    /// Counts the closed days that are missing or can still have changed. Returns how many days it wrote or corrected; null
    /// when another run is at work. Does nothing where the totals are switched off (<c>DailyTotals:Enabled=false</c>).
    /// </summary>
    Task<int?> FillAsync(CancellationToken cancel);
}
