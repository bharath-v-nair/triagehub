using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Modules.Ai.Protocol;

/// <summary>One chunk found for a question, with its fused score and the rank it had in each list (null: not in that list).</summary>
internal sealed record RetrievedChunk(string ChunkId, string DocId, string DocTitle, string Heading, string Body, bool Sample, double Score, long? TextRank, long? VectorRank);

/// <summary>
/// The per-site protocol index and hybrid search (ADR 0031): PostgreSQL full-text search and pgvector cosine distance,
/// each list's top 20 merged by reciprocal rank fusion (k = 60). The index is built on first use, keyed by site, corpus
/// version and embedding model. Full-text rank is BM25-like: each query term's PostgreSQL rank (a word in a heading counts
/// twice a word in the body) times the term's inverse document frequency in the site's corpus, so a
/// chunk full of "patient" does not beat a short one about "SpO2". Exact vector search: a site holds about a hundred chunks, so an approximate index would
/// only lose recall (add HNSW with iterative scans past ~10,000 chunks).
/// </summary>
internal sealed class ProtocolSearch(AiStore store, IAiGateway gateway, ProtocolCorpus corpus, TimeProvider time)
{
    /// <summary>After a failed corpus embedding, questions use full text alone for this long before embedding is tried again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    // Per process: one instance re-tries at most every five minutes; the chunks are already in for full text.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Site, string Version, string Model), DateTimeOffset> FailedAt = new();

    public const int Candidates = 20;
    public const int RrfK = 60;

    // Of a word in: the body, (not used), the title, the heading. Postgres counts a body word a tenth of a heading word, which let a
    // section with one word in its heading beat the section that holds the answer (measured on the development questions).
    private static readonly float[] WordWeights = [0.5f, 0.2f, 0.4f, 1f];

    public ProtocolCorpus Corpus => corpus;

    /// <summary>
    /// Builds the site's index if it is missing. Embedding happens outside any transaction; the insert is one short
    /// transaction, and two first questions racing both insert the same rows (no conflict, no lock held over the network).
    /// If embedding fails, the chunks still go in without vectors, so full-text search works; embedding is tried again
    /// after <see cref="RetryAfter"/>, so an outage does not make every question wait on the provider.
    /// </summary>
    /// <returns>The embedding model the index is keyed by.</returns>
    public async Task<string> EnsureIndexedAsync(AiCaller caller, string embeddingModel, CancellationToken cancellationToken)
    {
        var ready = await store.RunAsync(caller.SiteId, db => db.Database.SqlQuery<int>($"""
            select count(*)::int as "Value" from ai.protocol_corpus
             where site_id = {caller.SiteId} and corpus_version = {corpus.Version} and embedding_model = {embeddingModel}
            """).SingleAsync(cancellationToken), cancellationToken);
        var key = (caller.SiteId, corpus.Version, embeddingModel);
        if (ready > 0 || (FailedAt.TryGetValue(key, out var failed) && time.GetUtcNow() - failed < RetryAfter))
        {
            return embeddingModel;
        }

        var chunks = corpus.Chunks;
        var embedded = await gateway.EmbedAsync(
            new AiEmbeddingRequest(AiFeatures.ProtocolAssistant, [.. chunks.Select(c => c.SearchText)], caller) { ServerText = true }, cancellationToken);
        // Vectors from another model than the index key would mix two models' scores: kept out, like a failure.
        var vectors = embedded.Outcome == AiOutcome.Suggested && embedded.Model == embeddingModel ? embedded.Vectors : null;
        if (vectors is null && embedded.Outcome != AiOutcome.Off)
        {
            FailedAt[key] = time.GetUtcNow(); // a failure, over budget or another model: no re-embedding on every question
        }
        else if (vectors is not null)
        {
            FailedAt.TryRemove(key, out _);
        }

        await StoreAsync(caller, embeddingModel, vectors, cancellationToken);
        return embeddingModel;
    }

    /// <summary>Puts the chunks in without vectors when none is there: enough for a search by words, and no model is called.</summary>
    public async Task EnsureTextAsync(AiCaller caller, string embeddingModel, CancellationToken cancellationToken)
    {
        var stored = await store.RunAsync(caller.SiteId, db => db.Database.SqlQuery<int>($"""
            select count(*)::int as "Value" from ai.protocol_chunk
             where site_id = {caller.SiteId} and corpus_version = {corpus.Version} and embedding_model = {embeddingModel}
            """).SingleAsync(cancellationToken), cancellationToken);
        if (stored < corpus.Chunks.Count)
        {
            await StoreAsync(caller, embeddingModel, vectors: null, cancellationToken);
        }
    }

    private Task StoreAsync(AiCaller caller, string embeddingModel, IReadOnlyList<float[]>? vectors, CancellationToken cancellationToken)
    {
        var chunks = corpus.Chunks;
        return store.RunAsync(caller.SiteId, async db =>
        {
            string?[] literals = vectors is null ? new string?[chunks.Count] : [.. vectors.Select(Literal)];
            await db.Database.ExecuteSqlAsync($"""
                insert into ai.protocol_chunk (site_id, corpus_version, embedding_model, chunk_id, doc_id, doc_title, heading, body, sample, embedding)
                select {caller.SiteId}, {corpus.Version}, {embeddingModel}, c.id, c.doc, c.title, c.heading, c.body, c.sample, c.vec::vector
                  from unnest({chunks.Select(c => c.Id).ToArray()}::text[], {chunks.Select(c => c.DocId).ToArray()}::text[],
                              {chunks.Select(c => c.DocTitle).ToArray()}::text[], {chunks.Select(c => c.Heading).ToArray()}::text[],
                              {chunks.Select(c => c.Body).ToArray()}::text[], {chunks.Select(c => c.Sample).ToArray()}::boolean[],
                              {literals}::text[]) as c(id, doc, title, heading, body, sample, vec)
                on conflict (site_id, corpus_version, embedding_model, chunk_id)
                do update set embedding = coalesce(excluded.embedding, ai.protocol_chunk.embedding)
                """, cancellationToken);
            if (vectors is not null)
            {
                await db.Database.ExecuteSqlAsync($"""
                    insert into ai.protocol_corpus (site_id, corpus_version, embedding_model, chunk_count, indexed_at)
                    values ({caller.SiteId}, {corpus.Version}, {embeddingModel}, {chunks.Count}, now())
                    on conflict do nothing
                    """, cancellationToken);
            }

            return 0;
        }, cancellationToken);
    }

    /// <summary>
    /// The G.O. 998 form prints vital signs in short forms only ("RR &lt; 10"), and a nurse types them in full. The
    /// search gets both, for the words and for the similarity; the model still reads the question as it was asked.
    /// </summary>
    internal static string WithShortForms(string question) =>
        string.Join(' ', new[] { question }.Concat(ShortForms.Where(f => question.Contains(f.Words, StringComparison.OrdinalIgnoreCase)).Select(f => f.Short)));

    private static readonly (string Words, string Short)[] ShortForms =
    [
        ("respiratory rate", "RR"), ("breathing rate", "RR"), ("oxygen saturation", "SpO2"), ("pulse rate", "PR"), ("heart rate", "PR"),
        ("systolic", "SBP"), ("diastolic", "DBP"),
    ];

    /// <summary>The top chunks for a question: full text and (when a vector is given) cosine distance, fused by rank.</summary>
    public Task<List<RetrievedChunk>> SearchAsync(
        AiCaller caller, string embeddingModel, string question, float[]? questionVector, int top, CancellationToken cancellationToken)
    {
        var vector = questionVector is null ? null : Literal(questionVector);
        return store.RunAsync(caller.SiteId, db => db.Database.SqlQuery<RetrievedChunk>($"""
            with chunks as (
              select * from ai.protocol_chunk
               where site_id = {caller.SiteId} and corpus_version = {corpus.Version} and embedding_model = {embeddingModel}
            ),
            terms as (
              select distinct term
                from unnest(tsvector_to_array(to_tsvector('english', {WithShortForms(question)}))) as lexeme,
                     lateral plainto_tsquery('simple', lexeme) as term
               where numnode(term) > 0
            ),
            idf as (
              select t.term, ln(1 + ((select count(*) from chunks) - count(c.chunk_id) + 0.5) / (count(c.chunk_id) + 0.5)) as weight
                from terms t left join chunks c on c.search @@ t.term
               group by t.term
            ),
            -- rounded: the last decimal of a sum depends on the order of adding, and it decided between equal sections
            fts as (
              select chunk_id, row_number() over (order by score desc, chunk_id) as r
                from (select c.chunk_id, round(sum(i.weight * ts_rank({WordWeights}::real[], c.search, i.term))::numeric, 6) as score
                        from chunks c join idf i on c.search @@ i.term
                       group by c.chunk_id) as scored
               order by r limit {Candidates}
            ),
            vec as (
              select c.chunk_id, row_number() over (order by c.embedding <=> {vector}::vector, c.chunk_id) as r
                from chunks c
               where {vector}::text is not null and c.embedding is not null
               order by r limit {Candidates}
            )
            select c.chunk_id as "ChunkId", c.doc_id as "DocId", c.doc_title as "DocTitle", c.heading as "Heading", c.body as "Body",
                   c.sample as "Sample",
                   (coalesce(1.0 / ({RrfK} + fts.r), 0) + coalesce(1.0 / ({RrfK} + vec.r), 0))::float8 as "Score",
                   fts.r as "TextRank", vec.r as "VectorRank"
              from chunks c
              left join fts on fts.chunk_id = c.chunk_id
              left join vec on vec.chunk_id = c.chunk_id
             where fts.r is not null or vec.r is not null
             order by "Score" desc, c.chunk_id
             limit {top}
            """).ToListAsync(cancellationToken), cancellationToken);
    }

    /// <summary>pgvector's text form, "[0.1,0.2,…]", with invariant digits whatever the server's culture.</summary>
    public static string Literal(float[] vector) =>
        "[" + string.Join(',', vector.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]";
}
