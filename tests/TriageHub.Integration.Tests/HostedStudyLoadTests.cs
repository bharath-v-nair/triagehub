using System.Diagnostics;
using System.Text.RegularExpressions;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The hosted demo loads the study data once, in a process with little memory (<c>deploy/hosted/start.sh</c>): the free host has 512 MB for
/// everything. This runs the same command with the same heap limit and the memory settings of the image, so a load that has grown too big fails here and not on the host.
/// </summary>
public sealed class HostedStudyLoadTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    [Fact]
    public async Task The_study_data_loads_within_the_heap_limit_of_the_hosted_demo()
    {
        var cancel = TestContext.Current.CancellationToken;
        var command = Regex.Match(await File.ReadAllTextAsync(Repository.Path("deploy", "hosted", "start.sh"), cancel),
            @"DOTNET_GCHeapHardLimit=(?<limit>0x[0-9A-Fa-f]+) dotnet synthetic/TriageHub\.Synthetic\.dll load --profile study \\\s+--now (?<now>\S+)");
        Assert.True(command.Success, "start.sh no longer loads the study data this way");
        var start = new ProcessStartInfo("dotnet",
            [typeof(Outputs).Assembly.Location, "load", "--profile", "study", "--now", command.Groups["now"].Value, "--connection", env.Database.System])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        var settings = Regex.Matches(await File.ReadAllTextAsync(Repository.Path("deploy", "hosted", "Dockerfile"), cancel), @"(?<name>DOTNET_(gc|GC|Tiered)\w+)=(?<value>\w+)");
        Assert.NotEmpty(settings);
        foreach (Match setting in settings)
        {
            start.Environment[setting.Groups["name"].Value] = setting.Groups["value"].Value;
        }

        start.Environment["DOTNET_GCHeapHardLimit"] = command.Groups["limit"].Value;

        using var load = Process.Start(start)!;
        var output = load.StandardOutput.ReadToEndAsync(cancel);
        var errors = load.StandardError.ReadToEndAsync(cancel);
        await load.WaitForExitAsync(cancel);

        var text = await output + await errors;
        Assert.True(load.ExitCode == 0, $"Exit {load.ExitCode}: {text[..Math.Min(text.Length, 1500)]}");
        Assert.True(await Sql.CountAsync(env.Database.Superuser, "registration.arrival") > 5000);
    }
}
