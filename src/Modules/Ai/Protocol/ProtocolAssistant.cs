using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>One verified quote and where it came from.</summary>
/// <param name="Sample">The document is a sample procedure written for the simulated pilot; the screen says so.</param>
internal sealed record ProtocolCitation(string ChunkId, string Document, string Section, bool Sample, string Quote);

/// <summary>What the screen shows. <paramref name="Outcome"/> is one of <see cref="ProtocolOutcomes"/>.</summary>
/// <param name="Message">The server's fixed text for every outcome except an answer.</param>
internal sealed record ProtocolReply(
    Guid QuestionId, string Outcome, string? Answer, IReadOnlyList<ProtocolCitation> Citations, string? Message, string? Refusal,
    bool CacheHit, string CorpusVersion);

internal static class ProtocolOutcomes
{
    public const string Answered = "answered";
    public const string Refused = "refused";
    public const string NotFound = "not_found";
    public const string NoVerifiedAnswer = "no_verified_answer";
    public const string Unavailable = "unavailable";
    public const string Off = "off";
    public const string OverBudget = "over_budget";
    public const string InvalidQuestion = "invalid_question";
}

/// <summary>The server's words. The model never writes a refusal or an error the nurse reads.</summary>
internal static class ProtocolMessages
{
    public const string Treatment = "This is a treatment question. Ask the duty medical officer.";
    public const string PatientZone = "The triage screen sets the zone from the vitals. Enter them there, or use the printed chart.";
    public const string Unavailable = "Protocol help is unavailable. Use the printed chart.";
    public const string Off = "Protocol help is off. Use the printed chart.";
    public const string OverBudget = "Protocol help has reached today's limit. Use the printed chart.";
    public const string NotFound = "The protocol documents do not answer this. Ask the nurse in charge.";
    public const string NoVerifiedAnswer = "No verified answer. Check the printed chart or ask the nurse in charge.";
    public const string InvalidQuestion = "Type a question of up to 300 characters.";
}

/// <summary>
/// "Ask the protocol" (AI2, ADR 0031): screen → answer cache → hybrid retrieval → the gateway with the quote check →
/// the drug-and-dose check → the question log. Every path ends in a reply the screen can show; none throws to triage,
/// and triage never calls this.
/// </summary>
internal sealed class ProtocolAssistant(
    ProtocolSearch search, IAiGateway gateway, IFeatureSwitches switches, PromptCatalog prompts, AiOptions options, AiStore store,
    IIdGenerator ids, TimeProvider time)
{
    public const int MaxQuestionChars = 300;
    public const int TopChunks = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ProtocolReply> AskAsync(AiCaller caller, string? question, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var log = new QuestionLog(ids.NewId(), caller, time.GetUtcNow(), search.Corpus.Version);
        try
        {
            return await AskLoggedAsync(caller, question, log, clock, cancellationToken);
        }
        catch (Exception) when (!log.Written)
        {
            // The nurse left, or the database or provider failed: the question is still counted, as unavailable.
            // Best effort: when the database itself is down this write fails too, and the first error is the one that counts.
            log.Outcome = ProtocolOutcomes.Unavailable;
            try
            {
                await WriteLogAsync(log, (int)clock.ElapsedMilliseconds);
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    private async Task<ProtocolReply> AskLoggedAsync(AiCaller caller, string? question, QuestionLog log, Stopwatch clock, CancellationToken cancellationToken)
    {
        var text = ProtocolGuard.CleanQuestion(question ?? "");
        if (text.Length is 0 or > MaxQuestionChars)
        {
            return await FinishAsync(Reply(ProtocolOutcomes.InvalidQuestion, ProtocolMessages.InvalidQuestion));
        }

        if (options.Mode == AiMode.Off || !await switches.IsOnAsync(caller.SiteId, AiFeatures.ProtocolAssistant, cancellationToken))
        {
            return await FinishAsync(Reply(ProtocolOutcomes.Off, ProtocolMessages.Off));
        }

        if (ProtocolGuard.Screen(text) is { } refusal)
        {
            return await FinishAsync(Refuse(refusal));
        }

        // Only a question with no identifiers is cached or hashed: the masker changed nothing.
        var prompt = prompts.Active(AiFeatures.ProtocolAssistant);
        var identifierFree = PiiMasker.Mask(text, KnownIdentifiers.None).Text == text;
        var normalised = ProtocolGuard.NormaliseQuestion(text);
        log.QuestionHash = identifierFree ? ProtocolGuard.Hash(normalised) : null;
        log.PromptVersion = prompt.VersionLabel;
        var cacheKey = identifierFree ? ProtocolGuard.Hash($"{search.Corpus.Version}\n{prompt.VersionLabel}\n{ProtocolGuard.ChecksVersion}\n{normalised}") : null;
        if (cacheKey is not null && await CachedAsync(caller, cacheKey, cancellationToken) is { } cached
            && !ZoneGuard.Names(text, cached.Answer!, Shown(cached.Citations), Sections(cached.Citations)))
        {
            log.Cited = [.. cached.Citations.Select(c => c.ChunkId)];
            return await FinishAsync(cached with { QuestionId = log.Id });
        }

        var model = await search.EnsureIndexedAsync(caller, options.EmbeddingModelFor(), cancellationToken);
        var embedded = await gateway.EmbedAsync(new AiEmbeddingRequest(AiFeatures.ProtocolAssistant, [ProtocolSearch.WithShortForms(text)], caller), cancellationToken);
        var chunks = await search.SearchAsync(
            caller, model, text, embedded.Outcome == AiOutcome.Suggested ? embedded.Vectors![0] : null, TopChunks, cancellationToken);
        log.Retrieved = [.. chunks.Select(c => c.ChunkId)];
        if (chunks.Count == 0)
        {
            return await FinishAsync(Reply(ProtocolOutcomes.NotFound, ProtocolMessages.NotFound));
        }

        IReadOnlyList<string> sources = [.. chunks.Select(c => $"{c.DocTitle} › {c.Heading}\n{c.Body}")];
        var result = await gateway.SuggestAsync(
            new AiRequest(AiFeatures.ProtocolAssistant, text, caller, Sources: sources, Check: ProtocolGuard.QuoteCheck(sources)), cancellationToken);
        log.CallId = result.CallId;
        var reply = result switch
        {
            { Outcome: AiOutcome.Off } => Reply(ProtocolOutcomes.Off, ProtocolMessages.Off),
            { Outcome: AiOutcome.OverBudget } => Reply(ProtocolOutcomes.OverBudget, ProtocolMessages.OverBudget),
            { Outcome: AiOutcome.Fallback, Failure: AiFailure.Invalid } => Reply(ProtocolOutcomes.NoVerifiedAnswer, ProtocolMessages.NoVerifiedAnswer),
            { Outcome: AiOutcome.Fallback } => Reply(ProtocolOutcomes.Unavailable, ProtocolMessages.Unavailable),
            _ => Answered(result.Fields!, chunks, text),
        };

        if (reply.Outcome == ProtocolOutcomes.Answered && cacheKey is not null)
        {
            await StoreAsync(caller, cacheKey, prompt.VersionLabel, reply, cancellationToken);
        }

        return await FinishAsync(reply);

        ProtocolReply Reply(string outcome, string message, string? refusal = null) =>
            new(log.Id, outcome, null, [], message, refusal, false, search.Corpus.Version);

        ProtocolReply Refuse(ProtocolRefusal kind) => kind == ProtocolRefusal.Treatment
            ? Reply(ProtocolOutcomes.Refused, ProtocolMessages.Treatment, "treatment")
            : Reply(ProtocolOutcomes.Refused, ProtocolMessages.PatientZone, "patient_zone");

        ProtocolReply Answered(JsonObject fields, List<RetrievedChunk> found, string asked)
        {
            var kind = fields["kind"]!.GetValue<string>();
            var answer = fields["answer"]!.GetValue<string>();
            if (kind == "refused")
            {
                return Refuse(ProtocolGuard.RefusalFor(asked));
            }

            if (kind == "not_found")
            {
                return Reply(ProtocolOutcomes.NotFound, ProtocolMessages.NotFound);
            }

            var citations = fields["citations"]!.AsArray().Select(c =>
            {
                var chunk = found[int.Parse(c!["source"]!.GetValue<string>()[1..], System.Globalization.CultureInfo.InvariantCulture) - 1];
                return new ProtocolCitation(chunk.ChunkId, chunk.DocTitle, chunk.Heading, chunk.Sample, c["quote"]!.GetValue<string>());
            }).ToList();

            // Layer 3: whatever a source said, a drug or a dose is never shown as protocol, in the answer or in a quote.
            if (ProtocolGuard.NamesTreatment(answer) || citations.Any(c => ProtocolGuard.NamesTreatment(c.Quote)))
            {
                return Refuse(ProtocolRefusal.Treatment);
            }

            if (ZoneGuard.Names(asked, answer, Shown(citations), Sections(citations)))
            {
                return Refuse(ProtocolRefusal.PatientZone);
            }

            log.Cited = [.. citations.Select(c => c.ChunkId).Distinct()];
            return new ProtocolReply(log.Id, ProtocolOutcomes.Answered, answer, citations, null, null, false, search.Corpus.Version);
        }

        async Task<ProtocolReply> FinishAsync(ProtocolReply final)
        {
            log.Outcome = final.Outcome;
            log.Refusal = final.Refusal;
            log.CacheHit = final.CacheHit;
            log.Written = true; // a failed write is not retried as "unavailable"
            await WriteLogAsync(log, (int)clock.ElapsedMilliseconds);
            return final;
        }
    }

    private static List<string> Shown(IReadOnlyList<ProtocolCitation> citations) => [.. citations.SelectMany(c => new[] { c.Section, c.Quote })];

    private List<string> Sections(IReadOnlyList<ProtocolCitation> citations) =>
        [.. citations.Select(c => search.Corpus.ById.TryGetValue(c.ChunkId, out var chunk) ? $"{c.Section}\n{chunk.Body}" : c.Section)];

    /// <summary>The cache is best effort both ways: a fault reading it asks the model, a fault writing it keeps the reply.</summary>
    private async Task<ProtocolReply?> CachedAsync(AiCaller caller, string key, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadCacheAsync(caller, key, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task StoreAsync(AiCaller caller, string key, string promptVersion, ProtocolReply reply, CancellationToken cancellationToken)
    {
        try
        {
            await WriteCacheAsync(caller, key, promptVersion, reply, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
        }
    }

    private Task<ProtocolReply?> ReadCacheAsync(AiCaller caller, string key, CancellationToken cancellationToken) =>
        store.RunAsync(caller.SiteId, async db =>
        {
            var rows = await db.Database.SqlQuery<CachedAnswer>($"""
                update ai.protocol_answer set hits = hits + 1, last_hit_at = {time.GetUtcNow()}
                 where site_id = {caller.SiteId} and cache_key = {key}
                returning answer as "Answer", citations::text as "Citations"
                """).ToListAsync(cancellationToken);
            return rows is [var row]
                ? new ProtocolReply(Guid.Empty, ProtocolOutcomes.Answered, row.Answer, JsonSerializer.Deserialize<List<ProtocolCitation>>(row.Citations, Json)!,
                    null, null, true, search.Corpus.Version)
                : null;
        }, cancellationToken);

    private Task WriteCacheAsync(AiCaller caller, string key, string promptVersion, ProtocolReply reply, CancellationToken cancellationToken) =>
        store.RunAsync(caller.SiteId, async db =>
        {
            var now = time.GetUtcNow();
            return await db.Database.ExecuteSqlAsync($"""
                insert into ai.protocol_answer (site_id, cache_key, corpus_version, prompt_version, answer, citations, hits, created_at, last_hit_at)
                values ({caller.SiteId}, {key}, {search.Corpus.Version}, {promptVersion}, {reply.Answer}, {JsonSerializer.Serialize(reply.Citations, Json)}::jsonb, 0, {now}, {now})
                on conflict do nothing
                """, cancellationToken);
        }, cancellationToken);

    /// <summary>One row per question, whatever happened; never the question text. Written even when the caller has gone.</summary>
    private Task WriteLogAsync(QuestionLog log, int durationMs) =>
        store.RunAsync(log.Caller.SiteId, db => db.Database.ExecuteSqlAsync($"""
            insert into ai.protocol_question (id, site_id, staff_id, asked_at, outcome, refusal, cache_hit, corpus_version, prompt_version,
                                              call_id, retrieved, cited, question_hash, duration_ms)
            values ({log.Id}, {log.Caller.SiteId}, {log.Caller.StaffId}, {log.AskedAt}, {log.Outcome}, {log.Refusal}, {log.CacheHit},
                    {log.CorpusVersion}, {log.PromptVersion}, {log.CallId}, {log.Retrieved}, {log.Cited}, {log.QuestionHash}, {durationMs})
            """, CancellationToken.None), CancellationToken.None);

    private sealed record CachedAnswer(string Answer, string Citations);

    private sealed class QuestionLog(Guid id, AiCaller caller, DateTimeOffset askedAt, string corpusVersion)
    {
        public Guid Id => id;

        public AiCaller Caller => caller;

        public DateTimeOffset AskedAt => askedAt;

        public string CorpusVersion => corpusVersion;

        public string Outcome { get; set; } = "";

        public string? Refusal { get; set; }

        public bool CacheHit { get; set; }

        public string? PromptVersion { get; set; }

        public Guid? CallId { get; set; }

        public string[] Retrieved { get; set; } = [];

        public string[] Cited { get; set; } = [];

        public string? QuestionHash { get; set; }

        public bool Written { get; set; }
    }
}
