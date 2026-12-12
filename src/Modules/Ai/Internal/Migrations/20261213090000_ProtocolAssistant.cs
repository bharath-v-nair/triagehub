using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Ai.Internal.Migrations
{
    /// <summary>
    /// The protocol assistant (ADR 0031): the per-site corpus index (full text + pgvector), the question log and the answer
    /// cache. Plain SQL, because the vector column and the generated search column are not in the EF model: the module
    /// reads and writes them with SQL. The <c>vector</c> extension is created by the database administrator (it is not a
    /// trusted extension); the statement here only checks it is there.
    /// </summary>
    [DbContext(typeof(AiDbContext))]
    [Migration("20261213090000_ProtocolAssistant")]
    internal sealed class ProtocolAssistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                create extension if not exists vector;

                create table ai.protocol_corpus (
                  site_id uuid not null,
                  corpus_version text not null,
                  embedding_model text not null,
                  chunk_count integer not null,
                  indexed_at timestamptz not null,
                  primary key (site_id, corpus_version, embedding_model));

                create table ai.protocol_chunk (
                  site_id uuid not null,
                  corpus_version text not null,
                  embedding_model text not null,
                  chunk_id text not null,
                  doc_id text not null,
                  doc_title text not null,
                  heading text not null,
                  body text not null,
                  sample boolean not null,
                  embedding vector(768),
                  -- Headings weigh most: "RED > A. PHYSIOLOGICAL" says what a list of criteria is about.
                  search tsvector generated always as (
                    setweight(to_tsvector('english', heading), 'A') || setweight(to_tsvector('english', doc_title), 'B')
                    || setweight(to_tsvector('english', body), 'D')) stored,
                  primary key (site_id, corpus_version, embedding_model, chunk_id));
                create index ix_protocol_chunk_search on ai.protocol_chunk using gin (search);

                create table ai.protocol_question (
                  id uuid primary key,
                  site_id uuid not null,
                  staff_id uuid not null,
                  asked_at timestamptz not null,
                  outcome text not null constraint ck_protocol_question_outcome check (outcome in
                    ('answered', 'refused', 'not_found', 'no_verified_answer', 'unavailable', 'off', 'over_budget', 'invalid_question')),
                  refusal text constraint ck_protocol_question_refusal check (refusal in ('treatment', 'patient_zone')),
                  cache_hit boolean not null,
                  corpus_version text not null,
                  prompt_version text,
                  call_id uuid,
                  retrieved text[] not null,
                  cited text[] not null,
                  question_hash text,
                  duration_ms integer not null);
                create index ix_protocol_question_site_asked on ai.protocol_question (site_id, asked_at);

                create table ai.protocol_answer (
                  site_id uuid not null,
                  cache_key text not null,
                  corpus_version text not null,
                  prompt_version text not null,
                  answer text not null,
                  citations jsonb not null,
                  hits integer not null,
                  created_at timestamptz not null,
                  last_hit_at timestamptz not null,
                  primary key (site_id, cache_key));
                """);

            migrationBuilder.EnableSiteIsolation("ai", "protocol_corpus");
            migrationBuilder.EnableSiteIsolation("ai", "protocol_chunk");
            migrationBuilder.EnableSiteIsolation("ai", "protocol_question");
            migrationBuilder.EnableSiteIsolation("ai", "protocol_answer");

            // The question log is append-only, like the call log: what was asked and what came back is never rewritten.
            migrationBuilder.Sql($"revoke update, delete on ai.protocol_question from {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The extension stays: the administrator created it, and other databases on the server may use it.
            migrationBuilder.Sql("drop table ai.protocol_answer, ai.protocol_question, ai.protocol_chunk, ai.protocol_corpus;");
        }
    }
}
