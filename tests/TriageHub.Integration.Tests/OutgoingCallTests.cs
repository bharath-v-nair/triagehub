using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TriageHub.Modules.Ai.Internal;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Integration.Tests;

/// <summary>ASVS 15.3.2: a redirect from eHealth or the AI provider is a failed call. What was sent never goes on to another address.</summary>
public sealed class OutgoingCallTests : IAsyncLifetime
{
    private readonly ConcurrentQueue<string> _paths = [];
    private WebApplication _server = null!;
    private Uri _base = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Answers every call with 307, which keeps the method and the body, to an address on the same server.</summary>
    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.Run(context =>
        {
            _paths.Enqueue(context.Request.Path);
            if (!context.Request.Path.StartsWithSegments("/elsewhere"))
            {
                context.Response.Redirect("/elsewhere", permanent: false, preserveMethod: true);
            }

            return Task.CompletedTask;
        });
        await _server.StartAsync(Ct);
        _base = new Uri(_server.Urls.Single() + "/");
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Ehealth_is_never_followed_to_another_address()
    {
        await using var services = Adapters.Build(Adapters.Http(_base));

        await Assert.ThrowsAsync<PatientDirectoryUnavailableException>(() => services.GetRequiredService<IPatientDirectory>().SearchAsync("Synthetic Name", Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            services.GetRequiredService<IEhealthVisitSummary>().SendAsync(Guid.CreateVersion7(), "SYN-KL-0001", Adapters.Bundle("SYN-KL-0001"), Ct));

        Assert.Contains("/fhir/Patient/_search", _paths);
        Assert.Contains("/fhir/Bundle", _paths);
        Assert.DoesNotContain("/elsewhere", _paths);
    }

    [Fact]
    public async Task The_ai_provider_is_never_followed_to_another_address()
    {
        var options = new AiOptions(AiMode.Live, "test", _base, "test-model-1", 50);
        using var chat = ModelClients.Create(options, "test-only-key", PromptCatalog.Embedded, TimeProvider.System);
        using var embeddings = ModelClients.CreateEmbeddings(options, "test-only-key", TimeProvider.System);

        await Assert.ThrowsAnyAsync<Exception>(() => chat.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], null, Ct));
        await Assert.ThrowsAnyAsync<Exception>(() => embeddings.GenerateAsync(["hello"], null, Ct));

        Assert.Contains("/chat/completions", _paths);
        Assert.Contains("/embeddings", _paths);
        Assert.DoesNotContain("/elsewhere", _paths);
    }
}
