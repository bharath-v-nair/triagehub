using System.Net;
using Microsoft.AspNetCore.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Integration.Tests;

/// <summary>
/// A migrated, seeded database and the real host on it, for sign-in tests. Every seeded staff member has the same
/// synthetic password; the seeded coordinator and admin have a TOTP secret. Tests make their own devices and staff, so
/// they do not share state (the clock is shared and only moves forward).
/// </summary>
public sealed class SessionEnvironment(PostgresFixture postgres) : IAsyncLifetime
{
    public const string Password = "Synthetic-Pass-1";

    /// <summary>One hash for the whole run, with the app's own rounds, so a sign-in in a test never has to upgrade it.</summary>
    private static readonly Lazy<string> PasswordHash = new(() =>
        new PasswordHasher<string>(Microsoft.Extensions.Options.Options.Create(new PasswordHasherOptions { IterationCount = 210_000 })).HashPassword("staff", Password));

    public const string TotpSecret = "JBSWY3DPEHPK3PXP";
    public static readonly Guid Site1 = Seed.Site1;
    public static readonly Guid Site2 = Seed.Site2;

    internal TestDatabase Database { get; private set; } = null!;

    internal TestClock Clock { get; } = new();

    internal LogCapture Logs { get; } = new();

    internal ApiFactory Api { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Database = await postgres.CreateDatabaseAsync("session", migrateAndSeed: true);
        var hash = PasswordHash.Value;
        await Sql.ExecuteAsync(Database.Superuser, $"""
            update identity.staff set password_hash = '{hash}';
            update identity.staff set totp_secret = '{TotpSecret}' where user_name in ('central.coordinator', 'central.admin');
            """);
        Api = Create();
    }

    public async ValueTask DisposeAsync() => await Api.DisposeAsync();

    /// <summary>Tests share one client address, so the rate limits are out of the way unless a test asks for the real ones (<paramref name="defaultLimits"/>).</summary>
    internal ApiFactory Create(
        Dictionary<string, string>? settings = null, TestClock? clock = null, LogCapture? logs = null, bool defaultLimits = false,
        Action<IServiceCollection>? services = null)
    {
        var all = defaultLimits ? new Dictionary<string, string>() : new Dictionary<string, string>
        {
            ["RateLimits:IpPerMinute"] = "100000",
            ["RateLimits:WritesPerMinute"] = "100000",
            ["RateLimits:ReadsPerMinute"] = "100000",
        };
        all[$"Sites:{Site2}:TemperatureUnit"] = "C";
        foreach (var (name, value) in settings ?? [])
        {
            all[name] = value;
        }

        return new ApiFactory(Database.App, Database.System, clock ?? Clock, all, logs ?? Logs, services, Database.Analyst);
    }

    internal Browser NewBrowser(ApiFactory? api = null) => new((api ?? Api).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }), Clock);

    /// <summary>A registered device at a site (a fresh row, so the test owns it); returns its credential.</summary>
    internal async Task<(Guid Id, string Credential)> NewDeviceAsync(Guid siteId, string kind = "tablet")
    {
        var id = Guid.CreateVersion7();
        var credential = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await Sql.ExecuteAsync(Database.Superuser, $"""
            insert into identity.device (id, site_id, kind, label, credential_hash, enrolled_at)
            values ('{id}', '{siteId}', '{kind}', 'Test {kind}', '{HashOf(credential)}', now())
            """);
        return (id, credential);
    }

    /// <summary>A browser that holds a registered device's credential cookie.</summary>
    internal async Task<(Browser Browser, Guid DeviceId)> DeviceBrowserAsync(Guid siteId, string kind = "tablet", ApiFactory? api = null)
    {
        var (id, credential) = await NewDeviceAsync(siteId, kind);
        var browser = NewBrowser(api);
        browser.SetCookie(Browser.DeviceCookie, credential);
        return (browser, id);
    }

    internal async Task<Guid> NewStaffAsync(string role, Guid? siteId, string? totp = null)
    {
        var id = Guid.CreateVersion7();
        var hash = PasswordHash.Value;
        await Sql.ExecuteAsync(Database.Superuser, $"""
            insert into identity.staff (id, user_name, display_name, is_active, password_hash, totp_secret)
            values ('{id}', 'user.{id:N}', 'Test {role}', true, '{hash}', {(totp is null ? "null" : $"'{totp}'")});
            insert into identity.staff_role (id, staff_id, role, site_id, valid_from)
            values ('{Guid.CreateVersion7()}', '{id}', '{role}', {(siteId is null ? "null" : $"'{siteId}'")}, '2026-01-01+05:30')
            """);
        return id;
    }

    /// <summary>A new staff member with a central role, signed in on a laptop.</summary>
    internal async Task<Browser> CentralAsync(string role)
    {
        var staff = await NewStaffAsync(role, null, TotpSecret);
        var (browser, _) = await DeviceBrowserAsync(Site1, "laptop");
        var signIn = await browser.SignInAsync(UserName(staff), totp: TotpAt(Clock.GetUtcNow()));
        return signIn.IsSuccessStatusCode ? browser : throw new InvalidOperationException($"Sign-in as {role} failed: {signIn.StatusCode}");
    }

    /// <summary>One person with a central role and a role at the second hospital. The setup screen never makes one: these are rows in the database.</summary>
    internal async Task<Browser> BothAsync(string central, string atSite)
    {
        var staff = await NewStaffAsync(central, null, TotpSecret);
        await Sql.ExecuteAsync(Database.Superuser, $"""
            insert into identity.staff_role (id, staff_id, role, site_id, valid_from)
            values ('{Guid.CreateVersion7()}', '{staff}', '{atSite}', '{Site2}', '2026-01-01+05:30')
            """);
        var (browser, _) = await DeviceBrowserAsync(Site2, "laptop");
        var signIn = await browser.SignInAsync(UserName(staff), totp: TotpAt(Clock.GetUtcNow()));
        return signIn.IsSuccessStatusCode ? browser : throw new InvalidOperationException($"Sign-in as {central} and {atSite} failed: {signIn.StatusCode}");
    }

    internal async Task<string> ScalarAsync(string sql) => Convert.ToString(await Sql.ScalarAsync<object>(Database.Superuser, sql)) ?? "";

    internal static string UserName(Guid staffId) => $"user.{staffId:N}";

    internal static string HashOf(string credential) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(credential)));

    /// <summary>The 6-digit code (RFC 6238, SHA-1, 30 s) an authenticator app shows for <see cref="TotpSecret"/> at a time.</summary>
    internal static string TotpAt(DateTimeOffset time, string secret = TotpSecret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(secret.Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var key = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var counter = BitConverter.GetBytes(time.ToUnixTimeSeconds() / 30);
        Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0xF;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }
}

/// <summary>An HTTP client with a hand-made cookie jar (the host's cookies are Secure, the test server is plain http).</summary>
internal sealed class Browser(HttpClient client, TestClock clock)
{
    public const string DeviceCookie = "__Host-th_device";
    public const string SessionCookie = "__Host-th_session";
    public const string XsrfCookie = "__Host-th_xsrf";

    private readonly Dictionary<string, string> _jar = [];

    public Dictionary<string, string> RawSetCookies { get; } = [];

    public string? Cookie(string name) => _jar.GetValueOrDefault(name);

    public void SetCookie(string name, string value) => _jar[name] = value;

    public void DropCookie(string name) => _jar.Remove(name);

    public TestClock Clock => clock;

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body = null, bool xsrf = true, bool activity = false, Action<HttpRequestMessage>? tweak = null)
    {
        if (xsrf && Cookie(XsrfCookie) is null)
        {
            await SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false);
        }

        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (_jar.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _jar.Select(c => $"{c.Key}={c.Value}")));
        }

        if (xsrf && Cookie(XsrfCookie) is { } token)
        {
            request.Headers.Add("X-XSRF-TOKEN", token);
        }

        if (activity)
        {
            request.Headers.Add("X-User-Activity", "1");
        }

        if (!HttpMethods.IsGet(method.Method) && request.Headers.Contains("Idempotency-Key") is false)
        {
            request.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString());
        }

        tweak?.Invoke(request);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        foreach (var raw in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            var pair = raw.Split(';')[0].Split('=', 2);
            RawSetCookies[pair[0]] = raw;
            _jar[pair[0]] = pair[1];
        }

        return response;
    }

    public Task<HttpResponseMessage> GetAsync(string path, bool activity = false) => SendAsync(HttpMethod.Get, path, xsrf: false, activity: activity);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null, bool activity = true) =>
        SendAsync(HttpMethod.Post, path, body, activity: activity);

    public Task<HttpResponseMessage> SignInAsync(string userName, string pin = "4821", string password = SessionEnvironment.Password, string? totp = null) =>
        PostAsync("/api/v1/session", new { userName, password, pin, totp });

    public static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).TryGetProperty("code", out var code) ? code.GetString() : null;

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
}
