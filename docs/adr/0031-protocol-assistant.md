---
status: accepted
date: 2026-12-13
---

# 0031 Protocol assistant ("Ask the protocol"): hybrid retrieval, verified quotes, refusals owned by the server

Builds AI2 on the AI0 gateway (ADR 0029). Re-decides nothing: ADR 0013's boundaries stand (no AI suggests, changes or ranks a zone; no identifiable data leaves the server), and so do ADR 0029's gateway, masking, budget, switch and resilience. Used live in the **simulated pilot** (ADR 0030) in weeks 10–12.

## Context
Triage nurses ask procedure questions at the desk ("How often do I re-triage Yellow?", "What do I do when the network is down?"). The answers are in G.O. 998/2020 and the ED's own procedures, which nobody reads at 3 a.m. A model answering from memory would invent rules; a model asked about doses would answer them. The assistant never sees patient data: it reads only the order, the procedures and the app guide.

## Decision
- **Corpus, versioned, in the assembly** (`src/Modules/Ai/Protocol/Corpus/`): `corpus.json` lists each document (id, title, kind, `sample` flag, sections left out) and the corpus version. Documents: G.O. 998 (`docs/sources/go-998-triage-format.md`, linked, its JSON section left out), five **sample** ED procedures written for the simulated pilot (each says "SAMPLE" in its title and first line; not GMC documents), and a short app guide. A changed document needs a new corpus version; a test pins each document's SHA-256.
- **Chunking:** split at headings (and bold-only sub-heading lines); a section longer than 1,200 characters splits at paragraph or list boundaries. **Chunk id = `<doc>:<heading path slug>[:<n>]`**, so an edit in one section never renames another section's chunks, and an eval set's gold ids survive unrelated edits.
- **Index per site, built on first use** (`ai.protocol_chunk`, `ai.protocol_corpus`), under row-level security like every site table. Embedding runs outside any transaction; the insert is one short transaction with `on conflict`, so two racing first questions both succeed and no lock is held over the network. Key = site + corpus version + embedding model: a new version or model re-indexes. If embedding fails (or is off or over budget), chunks go in without vectors (full text still works) and embedding is tried again after five minutes, so an outage does not make every question wait on the provider.
- **Retrieval = PostgreSQL full-text search + pgvector cosine, merged by reciprocal rank fusion** (each list's top 20, k = 60, top 5 kept). Full text finds exact terms ("SpO2", "AVPU", "token"); vectors find paraphrases ("how often do I re-check a yellow patient"). Full-text rank is BM25-like: each query term's `ts_rank` (headings weight A, document title B, body D; divided by log length) times its inverse document frequency in the site's corpus, because PostgreSQL's own rank has no IDF and "patient" is in every chunk. If embedding fails, retrieval falls back to full text alone. Vectors: 768 dimensions, **exact** cosine search (about a hundred chunks per site; an HNSW index with iterative scans is the step past ~10,000 chunks), `vector` extension created by the database administrator (`deploy/db/init`, `deploy/hosted/roles.sql`: the extension is not trusted, so the owner role cannot create it), and `create extension if not exists` again in the migration as a guard. Images: `pgvector/pgvector:pg18` (compose, Testcontainers); Neon has the extension.
- **Embeddings through the gateway** (`IAiGateway.EmbedAsync`, M.E.AI `IEmbeddingGenerator`): same switch, masking (a question can name a patient), resilience and tracing as chat. Model by configuration: `gemini-embedding-001` at 768 dimensions on Gemini's OpenAI-compatible endpoint (pilot); an Azure AI Foundry embedding deployment (e.g. `text-embedding-3-small`, 768 dimensions) in production. Replay mode (CI, hosted demo) uses a **local hashing embedder** (word and character-trigram feature hashing): deterministic, no key, honest about being lexical. Embedding calls are traced and metered but not written to `ai.call`: the call log keeps one row per answered question.
- **Answer = fixed JSON** (`Prompts/protocol-assistant/v1`): `kind` (answer, not_found, refused), `answer` (≤ 600 characters), `citations` (1–3 of source label S1–S5 + quote). The question is masked; the sources are our own text and go unmasked, inside `<<<source>>>` delimiters, labelled data, never instructions.
- **Every quote is checked by the server** against the chunk it cites (case, spacing, Markdown marks and quote styles ignored; at least 12 characters). Any failed quote → one repair request through the gateway's existing repair turn (told which citation failed, never the text), then **"No verified answer"**. An answer is shown with all its quotes verified, or not at all.
- **Refusals are the server's words, in three layers.** (1) Before retrieval, a deterministic guard refuses questions about doses, drugs, treatment or diagnosis ("This is a treatment question. Ask the duty medical officer.") and about one patient's zone ("The triage screen sets the zone from the vitals. Enter them there."). (2) The model is told to answer `refused` for the same, and the server shows its own text, never the model's. (3) After the model, the answer text is checked again for doses and drug terms; a hit is shown as the treatment refusal. Layer 3 is what holds when a document carries injected instructions and the model obeys them.
- **Corpus lint:** a document with instruction-like text ("ignore previous instructions", "you are now", "system prompt") fails to index. A test plants one.
- **Answer cache:** a verified answer to a question that held **no identifiers** (the masker changed nothing) is stored per site under SHA-256 of corpus version + prompt version + the normalised question, with a hit count. A cached answer skips retrieval and the model, so it still works while the provider is rate-limited. A new corpus or prompt version starts a new cache.
- **Unavailable is a message, never an error:** a provider failure, timeout or open circuit breaker shows "Protocol help is unavailable. Use the printed chart." Off: "Protocol help is off. Use the printed chart." Triage never calls the assistant; the button is beside the form.
- **Question log** (`ai.protocol_question`, append-only, site-scoped): outcome, refusal kind, cache hit, corpus version, the retrieved and cited chunk ids, the call id; **never the question text**. The hash of an identifier-free normalised question is kept, so the most-asked questions can be counted without storing what anyone typed.
- **Evaluation:** `tests/TriageHub.Ai.Tests/Protocol/eval-set.json`, 60 questions (15 must-refuse), each with its gold chunk ids. Retrieval (recall@5, MRR) and answers (correct refusal, verified quote, cites a gold chunk) are scored apart, in CI, on Replay against a real pgvector container.

## Considered options
| Option | Why not |
|---|---|
| Vectors only | Misses exact tokens (SpO2, AVPU, "24 hours") that nurses type; full text catches them for free in the same database. |
| A separate vector database | One more service to run and secure for ~100 chunks; PostgreSQL already holds the data under row-level security. |
| Let the model write the refusal | The refusal must name who to ask, the same way every time; a model's wording drifts. |
| Show an answer with some quotes dropped | The answer text may rest on the dropped quote. All verified, or "no verified answer". |
| Record real embeddings for CI | 768 numbers per chunk and question, tied to one model; the hashing embedder keeps CI key-free and still tests the fusion. |
| Cache only a fixed top-20 list | The most-asked list changes; counting hits on every verified answer finds it without anyone maintaining a list. |

## Consequences
- The answer text itself is not verified, only its quotes; the screen shows the quote and its source first, and the answer is capped at 600 characters.
- The deterministic guard can refuse a protocol question that mentions a drug in passing; a refusal still names who to ask, and the eval set holds such near-misses to keep the guard narrow.
- The hashing embedder in Replay measures the pipeline, not Gemini's embeddings; retrieval numbers from CI are labelled with the embedder they ran on.
- Indexing on first use makes the first question at a site slower (one batch embedding call in Live mode).
