using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using TriageHub.Api;

namespace TriageHub.Integration.Tests;

/// <summary>ASVS 13.2.3: the public passwords of the local setup never start a Production server.</summary>
public class DefaultPasswordTests
{
    [Theory]
    [InlineData("Production", "app-local", false, true)]
    [InlineData("Production", "a-generated-one", false, false)]
    [InlineData("Production", "app-local", true, false)] // the open demo
    [InlineData("Development", "app-local", false, false)] // docker compose up
    public void Only_a_production_start_with_a_public_password_is_refused(string environment, string password, bool demo, bool refused)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Live"] = "Host=db;Username=triagehub_app;Password=a-generated-one",
            ["ConnectionStrings:System"] = $"Host=db;Username=triagehub_system;Password={password}",
            ["Demo:Enabled"] = demo.ToString(),
        }).Build();

        var error = Record.Exception(() => DefaultPasswords.Refuse(configuration, new HostingEnvironment { EnvironmentName = environment }));

        Assert.Equal(refused, error is InvalidOperationException);
        Assert.DoesNotContain(password, error?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void The_server_itself_does_not_start_in_production_with_a_public_password()
    {
        using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            host.UseEnvironment("Production").UseSetting("ConnectionStrings:Live", "Host=db;Username=triagehub_app;Password=app-local"));

        Assert.Contains("ConnectionStrings__Live", Assert.Throws<InvalidOperationException>(() => api.CreateClient()).Message, StringComparison.Ordinal);
    }
}
