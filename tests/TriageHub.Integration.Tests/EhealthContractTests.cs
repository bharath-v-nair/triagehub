using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TriageHub.EhealthStandIn;
using TriageHub.Modules.Integration;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Integration.Tests;

/// <summary>The eHealth stand-in on a free local port, one per test (its own data). <see cref="Unreachable"/> has nothing listening.</summary>
internal sealed class StandInHost : IAsyncDisposable
{
    public static readonly Uri Unreachable = new("http://127.0.0.1:1/");
    private readonly WebApplication _app;

    private StandInHost(WebApplication app, Uri baseUrl) => (_app, BaseUrl) = (app, baseUrl);

    public Uri BaseUrl { get; }

    public StandInState State => _app.Services.GetRequiredService<StandInState>();

    public static async Task<StandInHost> StartAsync()
    {
        var app = StandInApp.Build([], "http://127.0.0.1:0");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new StandInHost(app, new Uri(address.TrimEnd('/') + "/"));
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

/// <summary>The Integration module as the host wires it, from these settings alone (no database is touched).</summary>
internal static class Adapters
{
    public static ServiceProvider Build(Dictionary<string, string?> settings, LogCapture? logs = null)
    {
        settings.TryAdd("EhealthSender:Enabled", "false");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton(TimeProvider.System)
            .AddLogging(l =>
            {
                l.SetMinimumLevel(LogLevel.Trace);
                if (logs is not null)
                {
                    l.AddProvider(logs);
                }
            });
        services.AddIntegrationModule(configuration);
        return services.BuildServiceProvider();
    }

    public static Dictionary<string, string?> Http(Uri baseUrl) => new() { ["Ehealth:Adapter"] = "Http", ["Ehealth:BaseUrl"] = baseUrl.ToString() };

    /// <summary>A visit-summary bundle as the sender sends it: every resource names the patient by UHID.</summary>
    public static JsonObject Bundle(string uhid) => new()
    {
        ["resourceType"] = "Bundle",
        ["type"] = "collection",
        ["entry"] = new JsonArray(new JsonObject
        {
            ["resource"] = new JsonObject
            {
                ["resourceType"] = "Encounter",
                ["status"] = "finished",
                ["hospitalization"] = new JsonObject { ["dischargeDisposition"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "urn:triagehub:disposition", ["code"] = "discharged" }) } },
                ["subject"] = new JsonObject { ["identifier"] = new JsonObject { ["system"] = "urn:ehealth-kerala:uhid", ["value"] = uhid } },
            },
        }),
    };
}

/// <summary>
/// ADR 0012: what any <see cref="IPatientDirectory"/> must do, so the HTTP client can replace the fake (and a real eHealth
/// client the HTTP one) without registration noticing. Both directories hold the three people below.
/// </summary>
public abstract class PatientDirectoryContract : IAsyncDisposable
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <param name="available">False: a directory that does not answer (slow, down or unreachable).</param>
    private protected abstract Task<IPatientDirectory> DirectoryAsync(bool available = true);

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_exact_uhid_finds_that_person_in_any_case()
    {
        var match = Assert.Single(await (await DirectoryAsync()).SearchAsync("syn-kl-0001", Ct));

        Assert.Equal(new DirectoryPatient("SYN-KL-0001", "Meenakshi Varma", "female", 34, "00000 11111"), match);
    }

    [Fact]
    public async Task Part_of_a_name_matches_in_any_case()
    {
        var matches = await (await DirectoryAsync()).SearchAsync("nambiar", Ct);

        Assert.Contains(matches, m => m is { Uhid: "SYN-KL-0002", Name: "Gopan Nambiar", Sex: "male", AgeYears: 61 });
    }

    [Theory]
    [InlineData("0000022222")]
    [InlineData("00000-22222")]
    [InlineData("22222")]
    public async Task Part_of_a_phone_number_matches_whatever_the_spacing(string query)
    {
        var matches = await (await DirectoryAsync()).SearchAsync(query, Ct);

        Assert.Contains(matches, m => m.Uhid == "SYN-KL-0002");
    }

    [Theory]
    [InlineData("222")]
    [InlineData("Zzqx Nobody")]
    public async Task No_match_is_an_empty_list(string query)
    {
        Assert.Empty(await (await DirectoryAsync()).SearchAsync(query, Ct));
    }

    [Fact]
    public async Task A_directory_that_does_not_answer_ends_as_a_cancellation_by_the_callers_deadline()
    {
        var directory = await DirectoryAsync(available: false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();

        // Registration catches exactly this and carries on without the directory (SearchEndpoint, LinkEndpoints).
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => directory.SearchAsync("SYN-KL-0001", deadline.Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2.5), $"took {clock.Elapsed}");
    }
}

/// <summary>ADR 0012, ADR 0017: what any <see cref="IEhealthVisitSummary"/> must do.</summary>
public abstract class VisitSummaryContract : IAsyncDisposable
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected abstract Task<IEhealthVisitSummary> AdapterAsync(bool available = true);

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_resend_with_the_same_summary_id_returns_the_same_reference()
    {
        var adapter = await AdapterAsync();
        var id = Guid.CreateVersion7();

        var first = await adapter.SendAsync(id, "SYN-KL-0001", Adapters.Bundle("SYN-KL-0001"), Ct);
        var again = await adapter.SendAsync(id, "SYN-KL-0001", Adapters.Bundle("SYN-KL-0001"), Ct);
        var other = await adapter.SendAsync(Guid.CreateVersion7(), "SYN-KL-0001", Adapters.Bundle("SYN-KL-0001"), Ct);

        Assert.False(string.IsNullOrWhiteSpace(first));
        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public async Task An_outage_throws_so_the_sender_keeps_the_summary_and_retries()
    {
        var adapter = await AdapterAsync(available: false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<Exception>(() => adapter.SendAsync(Guid.CreateVersion7(), "SYN-KL-0001", Adapters.Bundle("SYN-KL-0001"), deadline.Token));
    }

    [Fact]
    public async Task The_record_link_is_absent_while_the_uhid_is_pending_and_escapes_the_uhid()
    {
        var adapter = await AdapterAsync();

        Assert.Null(adapter.PatientRecordLink(null));
        var link = adapter.PatientRecordLink("SYN KL/1")!;
        Assert.True(link.IsAbsoluteUri);
        Assert.EndsWith("/patients/SYN%20KL%2F1", link.AbsoluteUri, StringComparison.Ordinal);
    }
}

public sealed class FakePatientDirectoryContractTests : PatientDirectoryContract
{
    private protected override Task<IPatientDirectory> DirectoryAsync(bool available = true) => Task.FromResult(
        Adapters.Build(available ? [] : new() { ["Directory:FakeDelayMs"] = "5000" }).GetRequiredService<IPatientDirectory>());
}

public sealed class HttpPatientDirectoryContractTests : PatientDirectoryContract
{
    private StandInHost? _standIn;

    private protected override async Task<IPatientDirectory> DirectoryAsync(bool available = true)
    {
        _standIn = await StandInHost.StartAsync();
        return Adapters.Build(Adapters.Http(available ? _standIn.BaseUrl : StandInHost.Unreachable)).GetRequiredService<IPatientDirectory>();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_standIn is not null)
        {
            await _standIn.DisposeAsync();
        }
    }
}

public sealed class FakeVisitSummaryContractTests : VisitSummaryContract
{
    private protected override Task<IEhealthVisitSummary> AdapterAsync(bool available = true) => Task.FromResult(
        Adapters.Build(available ? [] : new() { ["Ehealth:FakeFail"] = "true" }).GetRequiredService<IEhealthVisitSummary>());
}

public sealed class HttpVisitSummaryContractTests : VisitSummaryContract
{
    private StandInHost? _standIn;

    private protected override async Task<IEhealthVisitSummary> AdapterAsync(bool available = true)
    {
        _standIn = await StandInHost.StartAsync();
        return Adapters.Build(Adapters.Http(available ? _standIn.BaseUrl : StandInHost.Unreachable)).GetRequiredService<IEhealthVisitSummary>();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_standIn is not null)
        {
            await _standIn.DisposeAsync();
        }
    }
}

/// <summary>
/// The HTTP adapter's own resilience (ADR 0012): a 2 s budget per call, one retry, a circuit breaker that stops calling an
/// eHealth that keeps failing, every outage reported as "directory unavailable", and no patient identifier in a URL or a log.
/// </summary>
public sealed class HttpEhealthAdapterTests : IAsyncLifetime
{
    private StandInHost _standIn = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _standIn = await StandInHost.StartAsync();

    public async ValueTask DisposeAsync() => await _standIn.DisposeAsync();

    private IPatientDirectory Directory(LogCapture? logs = null) => Adapters.Build(Adapters.Http(_standIn.BaseUrl), logs).GetRequiredService<IPatientDirectory>();

    [Theory]
    [InlineData(OutageMode.Down)]
    [InlineData(OutageMode.Slow)]
    public async Task An_outage_is_reported_as_directory_unavailable_within_two_seconds_even_with_a_patient_caller(OutageMode mode)
    {
        var directory = Directory();
        _standIn.State.Mode = mode;
        using var patient = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patient.CancelAfter(TimeSpan.FromSeconds(10));
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAsync<PatientDirectoryUnavailableException>(() => directory.SearchAsync("SYN-KL-0001", patient.Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2.5), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_failed_lookup_is_tried_twice_then_the_breaker_stops_calling_eHealth()
    {
        var directory = Directory();
        _standIn.State.Mode = OutageMode.Down;

        await Assert.ThrowsAsync<PatientDirectoryUnavailableException>(() => directory.SearchAsync("Varma", Ct));
        Assert.Equal(2, _standIn.State.DirectoryCalls);
        await Assert.ThrowsAsync<PatientDirectoryUnavailableException>(() => directory.SearchAsync("Varma", Ct));
        var open = Stopwatch.StartNew();
        await Assert.ThrowsAsync<PatientDirectoryUnavailableException>(() => directory.SearchAsync("Varma", Ct));

        Assert.Equal(4, _standIn.State.DirectoryCalls);
        Assert.True(open.Elapsed < TimeSpan.FromMilliseconds(150), $"open breaker took {open.Elapsed}");
    }

    [Fact]
    public async Task The_search_text_goes_in_the_request_body_never_the_url_or_a_log()
    {
        var logs = new LogCapture();
        var directory = Directory(logs);

        Assert.NotEmpty(await directory.SearchAsync("Meenakshi", Ct));
        _standIn.State.Mode = OutageMode.Down;
        await Assert.ThrowsAsync<PatientDirectoryUnavailableException>(() => directory.SearchAsync("Meenakshi", Ct));

        Assert.All(_standIn.State.DirectoryTargets, target => Assert.DoesNotContain("Meenakshi", target, StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(logs.Lines);
        Assert.DoesNotContain(logs.Lines, line => line.Contains("Meenakshi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_resent_summary_is_recorded_once_with_the_summary_id_as_its_identifier()
    {
        var adapter = Adapters.Build(Adapters.Http(_standIn.BaseUrl)).GetRequiredService<IEhealthVisitSummary>();
        var id = Guid.CreateVersion7();

        var reference = await adapter.SendAsync(id, "SYN-KL-0003", Adapters.Bundle("SYN-KL-0003"), Ct);
        await adapter.SendAsync(id, "SYN-KL-0003", Adapters.Bundle("SYN-KL-0003"), Ct);

        var received = Assert.Single(_standIn.State.Received);
        Assert.Equal(reference, received.Id);
        Assert.Equal(id.ToString(), received.Bundle["identifier"]!["value"]!.GetValue<string>());
        Assert.Equal("SYN-KL-0003", received.Uhid);
    }

    [Fact]
    public async Task A_bundle_without_the_patients_uhid_is_refused_and_not_recorded()
    {
        var adapter = Adapters.Build(Adapters.Http(_standIn.BaseUrl)).GetRequiredService<IEhealthVisitSummary>();
        var bundle = Adapters.Bundle("SYN-KL-0003");
        bundle["entry"]![0]!["resource"]!.AsObject().Remove("subject");

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => adapter.SendAsync(Guid.CreateVersion7(), "SYN-KL-0003", bundle, Ct));
        Assert.Empty(_standIn.State.Received);
    }

    [Fact]
    public void The_record_link_uses_the_browser_facing_address_when_one_is_set()
    {
        var settings = Adapters.Http(new Uri("http://ehealth:8080/"));
        settings["Ehealth:PublicBaseUrl"] = "http://localhost:8090/";

        var link = Adapters.Build(settings).GetRequiredService<IEhealthVisitSummary>().PatientRecordLink("SYN-KL-0001");

        Assert.Equal("http://localhost:8090/patients/SYN-KL-0001", link!.AbsoluteUri);
    }

    [Fact]
    public void The_fakes_are_the_default_and_the_http_adapter_needs_an_absolute_address()
    {
        Assert.Equal("ehealth.fake.invalid", Adapters.Build([]).GetRequiredService<IEhealthVisitSummary>().PatientRecordLink("SYN-KL-0001")!.Host);
        Assert.Throws<InvalidOperationException>(() => Adapters.Build(new() { ["Ehealth:Adapter"] = "Http" }));
        Assert.Throws<InvalidOperationException>(() => Adapters.Build(new() { ["Ehealth:Adapter"] = "Http", ["Ehealth:BaseUrl"] = "ehealth:8080" }));
        Assert.Throws<InvalidOperationException>(() => Adapters.Build(new() { ["Ehealth:Adapter"] = "Carrier pigeon" }));
    }
}
