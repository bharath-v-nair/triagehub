using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The protocol index and hybrid search (ADR 0031) against PostgreSQL 18 + pgvector: built on first use per site, keyed
/// by corpus version and embedding model, isolated by row-level security, full text and vectors fused by rank.
/// Replay mode, so vectors come from the local hashing embedder and no key is needed.
/// </summary>
public sealed class ProtocolSearchTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ApiFactory ReplayApi() => env.Create(new Dictionary<string, string>
    {
        ["Ai:Mode"] = "Replay",
        ["Ai:FeaturesOnByDefault"] = "true",
    });

    private static async Task<T> InScopeAsync<T>(ApiFactory api, Guid site, Func<ProtocolSearch, IAiGateway, Task<T>> work)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(site), Cancel);
        return await work(scope.ServiceProvider.GetRequiredService<ProtocolSearch>(), scope.ServiceProvider.GetRequiredService<IAiGateway>());
    }

    private static async Task<List<RetrievedChunk>> AskAsync(ApiFactory api, AiCaller caller, string question, bool withVector = true) =>
        await InScopeAsync(api, caller.SiteId, async (search, gateway) =>
        {
            var model = await search.EnsureIndexedAsync(caller, HashingEmbeddingGenerator.ModelId, Cancel);
            var vector = withVector
                ? (await gateway.EmbedAsync(new AiEmbeddingRequest(AiFeatures.ProtocolAssistant, [question], caller), Cancel)).Vectors![0]
                : null;
            return await search.SearchAsync(caller, model, question, vector, 5, Cancel);
        });

    [Theory]
    [InlineData("How often do I re-triage a Yellow patient?", "sop01:intervals-by-zone")]
    [InlineData("What SpO2 makes a patient Red?", "go998:2-triage-format-reproduced-in-original/red/a-physiological")]
    [InlineData("What should I do when the wifi is down?", "sop02:network-down-wi-fi-drop")]
    [InlineData("Can a nurse lower a red zone?", "sop05:red-is-locked-for-nurses")]
    [InlineData("How long can a patient stay in the emergency department?", "sop04:the-24-hour-limit")]
    public async Task The_chunk_that_answers_is_in_the_top_five(string question, string expected)
    {
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());

        var found = await AskAsync(ReplayApi(), caller, question);

        Assert.Contains(expected, found.Select(c => c.ChunkId));
        Assert.InRange(found.Count, 1, 5);
        Assert.True(found.Zip(found.Skip(1)).All(p => p.First.Score >= p.Second.Score), "results are ordered by fused score");
    }

    [Fact]
    public async Task Ranks_from_both_lists_are_fused_and_full_text_alone_still_works()
    {
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var api = ReplayApi();

        var hybrid = await AskAsync(api, caller, "AVPU score for Red");
        var textOnly = await AskAsync(api, caller, "AVPU score for Red", withVector: false);

        Assert.Contains(hybrid, c => c.TextRank is not null && c.VectorRank is not null);
        Assert.All(textOnly, c => Assert.Null(c.VectorRank));
        Assert.Contains("go998:2-triage-format-reproduced-in-original/red/a-physiological", textOnly.Select(c => c.ChunkId));
    }

    [Fact]
    public async Task The_index_is_built_once_per_site_and_version_and_one_site_never_sees_anothers()
    {
        var api = ReplayApi();
        var first = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var second = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());

        await AskAsync(api, first, "token number for green patients");
        await AskAsync(api, first, "token number for green patients");
        var chunks = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_chunk where site_id = '{first.SiteId}'");
        var corpora = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_corpus where site_id = '{first.SiteId}'");
        var seenFromSecond = await InScopeAsync(api, second.SiteId, (search, _) =>
            search.SearchAsync(second, HashingEmbeddingGenerator.ModelId, "token number for green patients", null, 5, Cancel));

        // Row-level security, not the WHERE clause: the app role in the second site's scope reads no rows at all.
        var appSeesChunks = await Sql.ScalarAsync<long>(env.Database.App, "select count(*) from ai.protocol_chunk", Sql.SiteScope(second.SiteId));
        var appSeesCorpora = await Sql.ScalarAsync<long>(env.Database.App, "select count(*) from ai.protocol_corpus", Sql.SiteScope(second.SiteId));
        var writeIntoFirst = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ScalarAsync<int>(env.Database.App, $"""
            insert into ai.protocol_corpus (site_id, corpus_version, embedding_model, chunk_count, indexed_at)
            values ('{first.SiteId}', 'x', 'y', 0, now()) returning 1
            """, Sql.SiteScope(second.SiteId)));

        Assert.Equal(ProtocolCorpus.Embedded.Chunks.Count, chunks);
        Assert.Equal(1, corpora);
        Assert.Empty(seenFromSecond);
        Assert.Equal(0, appSeesChunks);
        Assert.Equal(0, appSeesCorpora);
        Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, writeIntoFirst.SqlState);
    }

    [Fact]
    public async Task After_a_failed_embedding_questions_use_full_text_until_the_cool_down_ends()
    {
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var gateway = new DownGateway();
        var time = new StepClock();
        var api = ReplayApi();

        async Task EnsureAsync()
        {
            await using var scope = api.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<TriageHub.Modules.Ai.Internal.AiStore>();
            await new ProtocolSearch(store, gateway, ProtocolCorpus.Embedded, time).EnsureIndexedAsync(caller, "down-model", Cancel);
        }

        await EnsureAsync();
        await EnsureAsync();
        var during = gateway.Calls;
        time.Now += ProtocolSearch.RetryAfter;
        await EnsureAsync();
        var chunks = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_chunk where site_id = '{caller.SiteId}'");

        Assert.Equal(1, during);
        Assert.Equal(2, gateway.Calls);
        Assert.Equal(ProtocolCorpus.Embedded.Chunks.Count, chunks);
    }

    [Fact]
    public async Task Two_first_questions_racing_at_a_new_site_both_succeed_and_index_once()
    {
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var api = ReplayApi();

        var both = await Task.WhenAll(
            AskAsync(api, caller, "token number for green patients"), AskAsync(api, caller, "How often do I re-triage a Yellow patient?"));
        var chunks = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_chunk where site_id = '{caller.SiteId}'");
        var corpora = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_corpus where site_id = '{caller.SiteId}'");

        Assert.All(both, Assert.NotEmpty);
        Assert.Equal(ProtocolCorpus.Embedded.Chunks.Count, chunks);
        Assert.Equal(1, corpora);
    }

    [Fact]
    public async Task Vectors_from_another_model_than_the_index_key_are_kept_out()
    {
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var gateway = new DownGateway { Outcome = AiOutcome.Suggested };
        var api = ReplayApi();
        await using var scope = api.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<TriageHub.Modules.Ai.Internal.AiStore>();

        await new ProtocolSearch(store, gateway, ProtocolCorpus.Embedded, TimeProvider.System).EnsureIndexedAsync(caller, "keyed-model", Cancel);
        var withVectors = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_chunk where site_id = '{caller.SiteId}' and embedding is not null");

        Assert.Equal(0, withVectors);
    }

    private sealed class DownGateway : IAiGateway
    {
        public int Calls { get; private set; }

        public AiOutcome Outcome { get; init; } = AiOutcome.Fallback;

        public Task<AiResult> SuggestAsync(AiRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AiAgentResult> RunAgentAsync(AiAgentRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AiEmbeddings> EmbedAsync(AiEmbeddingRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Outcome == AiOutcome.Suggested
                ? new AiEmbeddings(Outcome, [.. request.Inputs.Select(_ => new float[768])], "down-model")
                : new AiEmbeddings(Outcome, null, "down-model"));
        }
    }

    private sealed class StepClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Without_vectors_the_chunks_still_go_in_and_the_next_question_adds_them()
    {
        var site = Guid.CreateVersion7();
        var caller = new AiCaller(Guid.CreateVersion7(), site);
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into ai.feature_switch (site_id, feature, enabled, reason, changed_by, changed_at)
            values ('{site}', 'protocol-assistant', false, 'evaluation', '{Guid.CreateVersion7()}', now())
            """);
        var api = ReplayApi();

        var whileOff = await AskAsync(api, caller, "token number for green patients", withVector: false);
        var withoutVectors = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_chunk where site_id = '{site}' and embedding is null");
        await Sql.ExecuteAsync(env.Database.Superuser, $"delete from ai.feature_switch where site_id = '{site}'");
        await AskAsync(api, caller, "token number for green patients");
        var stillMissing = await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from ai.protocol_chunk where site_id = '{site}' and embedding is null");

        Assert.NotEmpty(whileOff); // full-text search works on chunks stored without vectors
        Assert.Equal(ProtocolCorpus.Embedded.Chunks.Count, withoutVectors);
        Assert.Equal(0, stillMissing);
    }
}
