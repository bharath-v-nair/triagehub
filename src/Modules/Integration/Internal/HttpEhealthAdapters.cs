using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Modules.Integration.Internal;

/// <summary>
/// Which eHealth adapters the host uses (ADR 0012): <c>Ehealth:Adapter</c> = <c>Fake</c> (default; tests) or <c>Http</c>
/// (the stand-in in docker compose, later a real eHealth API) at <c>Ehealth:BaseUrl</c>. <c>Ehealth:PublicBaseUrl</c> is the
/// address a browser opens for "Open in eHealth" when the API reaches eHealth by another name. A bad setting stops startup.
/// </summary>
internal sealed record EhealthOptions(bool UsesHttp, Uri? BaseUrl, Uri? PublicBaseUrl)
{
    public static EhealthOptions From(IConfiguration configuration)
    {
        var adapter = configuration["Ehealth:Adapter"] ?? "Fake";
        if (adapter.Equals("Fake", StringComparison.OrdinalIgnoreCase))
        {
            return new(false, null, null);
        }

        if (!adapter.Equals("Http", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ehealth:Adapter is Fake or Http");
        }

        var baseUrl = Absolute(configuration["Ehealth:BaseUrl"]) ?? throw new InvalidOperationException("Ehealth:Adapter=Http needs Ehealth:BaseUrl, an absolute http(s) URL");
        var publicUrl = configuration["Ehealth:PublicBaseUrl"] is { Length: > 0 } text
            ? Absolute(text) ?? throw new InvalidOperationException("Ehealth:PublicBaseUrl must be an absolute http(s) URL")
            : baseUrl;
        return new(true, baseUrl, publicUrl);
    }

    /// <summary>With a trailing slash, so relative paths keep any base path.</summary>
    private static Uri? Absolute(string? text) =>
        Uri.TryCreate(text?.TrimEnd('/') + "/", UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
}

/// <summary>
/// The two HTTP clients and their resilience pipelines (Microsoft.Extensions.Http.Resilience, built on Polly). Each call has
/// a 2 s budget in all; inside it one retry after 200 ms (both calls are safe to repeat: a search reads, a summary carries its
/// idempotency key) and a circuit breaker that, once half the calls in 30 s fail (at least 4), stops calling for 15 s so
/// registration gets "unavailable" at once instead of waiting on a dead service. Each attempt has its own 900 ms timeout.
/// The adapters are singletons that ask the factory for a client per call, so handlers rotate (DNS changes are picked up).
/// </summary>
internal static class HttpEhealthAdapters
{
    public const string DirectoryClient = "ehealth-directory";
    public const string SummaryClient = "ehealth-summary";

    public static void Add(IServiceCollection services, EhealthOptions options)
    {
        foreach (var name in new[] { DirectoryClient, SummaryClient })
        {
            services.AddHttpClient(name, client =>
                {
                    client.BaseAddress = options.BaseUrl;
                    client.Timeout = Timeout.InfiniteTimeSpan; // the pipeline's 2 s budget is the timeout
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/fhir+json");
                })
                // A redirect would carry a name or a UHID to an address that nobody set (ASVS 15.3.2): it counts as a failure.
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
                .AddResilienceHandler(name, pipeline => pipeline
                    .AddTimeout(TimeSpan.FromSeconds(2))
                    .AddRetry(new HttpRetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.FromMilliseconds(200), BackoffType = DelayBackoffType.Constant, UseJitter = true })
                    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions { FailureRatio = 0.5, MinimumThroughput = 4, SamplingDuration = TimeSpan.FromSeconds(30), BreakDuration = TimeSpan.FromSeconds(15) })
                    .AddTimeout(TimeSpan.FromMilliseconds(900)));
        }

        services.AddSingleton<IPatientDirectory, HttpPatientDirectory>()
            .AddSingleton<IEhealthVisitSummary>(sp => new HttpEhealthVisitSummary(sp.GetRequiredService<IHttpClientFactory>(), options.PublicBaseUrl!));
    }
}

/// <summary>
/// Searches eHealth with a FHIR <c>POST Patient/_search</c> (<c>_content</c> = the text), so the name, phone or UHID is
/// in the body and never in a URL, an access log or a trace. Every failure that is not the caller's own deadline becomes
/// <see cref="PatientDirectoryUnavailableException"/> (fail safe); the log line names only the kind of failure.
/// </summary>
internal sealed class HttpPatientDirectory(IHttpClientFactory clients, TimeProvider time, ILogger<HttpPatientDirectory> logger) : IPatientDirectory
{
    public async Task<IReadOnlyList<DirectoryPatient>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await clients.CreateClient(HttpEhealthAdapters.DirectoryClient)
                .PostAsync("fhir/Patient/_search", new FormUrlEncodedContent([new("_content", query)]), cancellationToken);
            response.EnsureSuccessStatusCode();
            var bundle = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken) ?? throw new InvalidDataException("empty body");
            return EhealthFhir.Patients(bundle, time.GetUtcNow());
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("eHealth patient directory unavailable ({Error})", exception.GetType().Name);
            throw new PatientDirectoryUnavailableException(exception.GetType().Name, exception);
        }
    }
}

/// <summary>
/// Posts the visit summary as a FHIR Bundle whose <c>identifier</c> is the summary id, so a resend after a lost reply finds
/// the first record instead of making a second. Returns eHealth's id for it; any failure throws and the sender retries.
/// </summary>
internal sealed class HttpEhealthVisitSummary(IHttpClientFactory clients, Uri publicBaseUrl) : IEhealthVisitSummary
{
    public const string SummaryIdSystem = "urn:triagehub:visit-summary";

    public async Task<string> SendAsync(Guid summaryId, string uhid, JsonObject bundle, CancellationToken cancellationToken)
    {
        var body = bundle.DeepClone().AsObject();
        body["identifier"] = new JsonObject { ["system"] = SummaryIdSystem, ["value"] = summaryId.ToString() };
        using var response = await clients.CreateClient(HttpEhealthAdapters.SummaryClient).PostAsJsonAsync("fhir/Bundle", body, cancellationToken);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        return created?["id"] is JsonValue id && id.TryGetValue<string>(out var reference) && reference.Length > 0
            ? reference
            : throw new InvalidDataException("eHealth answered without an id for the summary");
    }

    public Uri? PatientRecordLink(string? uhid) => uhid is null ? null : new Uri(publicBaseUrl, $"patients/{Uri.EscapeDataString(uhid)}");
}

/// <summary>Hand-mapped FHIR R4 Patient → <see cref="DirectoryPatient"/> (ADR 0012). An entry without a UHID, name, known gender or birth date is skipped.</summary>
internal static class EhealthFhir
{
    public const string UhidSystem = "urn:ehealth-kerala:uhid";
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);
    private static readonly string[] Genders = ["male", "female", "other"];

    public static IReadOnlyList<DirectoryPatient> Patients(JsonObject bundle, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.ToOffset(Ist).DateTime);
        var people = new List<DirectoryPatient>();
        foreach (var patient in (bundle["entry"] as JsonArray ?? []).Select(e => e?["resource"]).OfType<JsonObject>())
        {
            var uhid = (patient["identifier"] as JsonArray ?? []).Where(i => Text(i?["system"]) == UhidSystem).Select(i => Text(i?["value"])).FirstOrDefault();
            var name = Text(patient["name"]?[0]?["text"]);
            var gender = Text(patient["gender"]);
            if (Text(patient["resourceType"]) != "Patient" || string.IsNullOrWhiteSpace(uhid) || string.IsNullOrWhiteSpace(name)
                || !Genders.Contains(gender) || !DateOnly.TryParseExact(Text(patient["birthDate"]), "yyyy-MM-dd", out var born) || born > today)
            {
                continue;
            }

            var phone = (patient["telecom"] as JsonArray ?? []).Where(t => Text(t?["system"]) == "phone").Select(t => Text(t?["value"])).FirstOrDefault();
            people.Add(new DirectoryPatient(uhid, name, gender!, Age(born, today), phone));
        }

        return people;
    }

    private static int Age(DateOnly born, DateOnly today)
    {
        var age = today.Year - born.Year;
        return born.AddYears(age) > today ? age - 1 : age;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
