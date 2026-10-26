using Microsoft.Extensions.Configuration;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Integration.Internal;

/// <summary>Two synthetic people (fictional names; phones start with 0, which no Indian mobile does). <c>Directory:FakeDelayMs</c> slows it down for timeout tests.</summary>
internal sealed class FakePatientDirectory(IConfiguration configuration) : IPatientDirectory
{
    private static readonly DirectoryPatient[] People =
    [
        new("SYN-KL-0001", "Meenakshi Varma", "female", 34, "00000 11111"),
        new("SYN-KL-0002", "Gopan Nambiar", "male", 61, "00000 22222"),
        new("SYN-KL-0003", "Anil Kurup", "male", 45, "00000 33333"),
    ];

    public async Task<IReadOnlyList<DirectoryPatient>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var delay = configuration.GetValue("Directory:FakeDelayMs", 0);
        if (delay > 0)
        {
            await Task.Delay(delay, cancellationToken);
        }

        var digits = new string(query.Where(char.IsDigit).ToArray());
        return [.. People.Where(p =>
            p.Uhid.Equals(query, StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (digits.Length >= 4 && new string(p.Phone!.Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal)))];
    }
}
