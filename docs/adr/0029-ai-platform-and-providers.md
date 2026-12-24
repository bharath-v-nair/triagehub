---
status: accepted
date: 2026-12-12
---

# 0029 AI platform: one gateway, Gemini for the synthetic pilot, Azure AI Foundry (Central India) for production

Supersedes only the **provider list** of ADR 0013 (Ollama in development, DeepSeek for the demo, "never Azure"). ADR 0013's hard boundaries stand unchanged: no AI suggests, changes or ranks a zone or treatment, and identifiable data never goes to an external model.

## Context
The AI layer (AI0 platform, then AI1 voice vitals, AI2 protocol assistant, AI4 study-data assistant) needs one place where every model call is controlled. The pilot uses synthetic data only and has no budget; a real deployment holds health data under the DPDP Act 2023 and must keep it in India. CI and the hosted demo must run with no API key and no cost.

## Decision
- **One gateway, `src/Modules/Ai`, behind Microsoft.Extensions.AI `IChatClient` (10.11.1).** Every call goes: feature switch → budget → mask identifiers → model → schema check (one repair) → unmask → ledger id. Other modules see only `Contracts` (`IAiGateway`).
- **Provider = any OpenAI-compatible chat endpoint, chosen by configuration only** (`Ai:Endpoint`, `Ai:Model`, key):
  - synthetic pilot: **Gemini API free tier** through its OpenAI-compatible endpoint (`generativelanguage.googleapis.com/v1beta/openai/`);
  - production: **Azure AI Foundry, Central India region** (data residency), the same client pointed at the resource's `/openai/v1/` endpoint. Production auth is a managed identity (added with the deployment; not run in the pilot).
  - One adapter (`Microsoft.Extensions.AI.OpenAI`) serves both, so the swap is a config change, not code.
- **Speech (AI1): superseded by [ADR 0048](0048-voice-vital-signs.md)** (25 Dec 2026): the browser's own speech recognition, for demo data only, behind its own interface. It was Azure AI Speech, F0 tier.
- **Pinned exact model ids, never an alias.** Default `gemini-3.6-flash`; `Ai:Model` containing `latest` is refused at start-up. A model change is a config change with a re-run of the eval sets. Check the free-tier quota for the pinned id at the first live recording.
- **Modes:** `Off` (default; every call answers "off"), `Live`, `Replay` and `Record`. CI and the hosted demo (`deploy/hosted/start.sh`, which also switches features on by default, synthetic data only) run `Replay`: answers come from recordings embedded in the assembly (`src/Modules/Ai/Recordings/<prompt id>.json`), keyed by prompt id + SHA-256 of the masked conversation, so no key exists on Render and nothing leaves the server. An unrecorded conversation is the fallback. `Record` runs on a developer's Mac only: the key comes from `Ai:ApiKey` or, if absent, the Keychain item `gemini-api-key` (read only in this mode, never logged or written); each successful turn is appended to `Ai:RecordingsPath` as masked text, reviewed, then committed.
- **`Live` with no key runs as `Off`** (24 Dec 2026): the API starts, logs `Feature off` with the name of the setting, and every feature answers "off". An optional setting never stops triage. `Record` (a developer's mode) still stops with an error.
- **Resilience (one policy, ours; the OpenAI client's own retries are off), Polly 8:** per-attempt timeout 8 s, whole call 20 s; up to 2 retries on 408, 429, 5xx, connection failures and attempt timeouts, with jittered exponential backoff that takes the provider's `Retry-After` when sent; a `Retry-After` over 5 s is not waited for (the nurse types instead); a circuit breaker opens at 50% failures over at least 6 model attempts in 60 s (two failed gateway calls with their retries), for 30 s. The HTTP client's own timeout is only a backstop at the whole-call limit. Provider errors are replaced, innermost, by status and wait only, because an error body can quote the request back into a trace. The caller's cancellation is never retried. All settings under `Ai:Resilience:*`.
- **Known gaps (accepted for now):** streaming skips the circuit breaker and uses the wall clock (no feature streams yet); a 429's `retryDelay` in the response body is not read, only the `Retry-After` header; an HTTP-date `Retry-After` is measured against the system clock, not the injected one. Fix each when a feature needs it.
- **Streaming:** the client streams (bounded by the whole-call timeout, not retried once text has flowed), but fixed-shape features never use it: an answer is checked whole against its schema, and a placeholder split across chunks could not be unmasked safely. AI2's free-text answers are the first user.
- **Tracing:** one trace per gateway call on the `TriageHub.Ai` source (picked up by `TriageHub.*` in `src/TriageHub.Api/Telemetry.cs`): the gateway span carries `gen_ai.provider.name` (`gcp.gemini`), `gen_ai.request.model`, the prompt id, version and hash, outcome, attempts, the call's total tokens and estimated cost (latency is the span's duration); each model attempt is a child `chat` span from Microsoft.Extensions.AI with its own `gen_ai.usage.*` (so tokens are counted once) and sensitive data off. A Keychain read has a 5 s limit and kills a blocked `security` process. Metrics `triagehub.ai.calls` and `triagehub.ai.cost`. No prompt or answer text anywhere.
- **Prompts are versioned files in git** (`Prompts/<feature>/v<n>.md` + `v<n>.schema.json`, embedded in the assembly). `Prompts/prompts.lock.json` pins each version's SHA-256: editing a shipped version fails CI; a change is a new version.
- **Fixed-shape output, validated by our own code.** Each feature has a JSON Schema; every object sets `additionalProperties: false`, so a hallucinated field is rejected. The validator enforces a small keyword set and refuses a schema that uses any other keyword, so a schema never promises more than is checked. One repair try, told only the failing paths; then the fallback ("enter by hand"). A partly valid answer is never salvaged.
- **Identifiers are masked before any call and unmasked after**, per call (`[NAME_1]`, `[PHONE_1]`, `[UHID_1]`, `[EMAIL_1]`, `[ID_1]`): first the values the caller knows, then shapes in free text. Vital signs and times never match.
- **Logs carry ids, counts and error kinds, never prompt or answer content**, and never a field name the model invented.
- **Architecture test:** the `Triage` and `Rules` assemblies reference neither the Ai module nor Microsoft.Extensions.AI; no feature schema may contain a zone, colour, priority, category, urgency or acuity field.

## Considered options
| Option | Why not |
|---|---|
| Keep ADR 0013's Ollama + DeepSeek | Ollama strains a 16 GB laptop next to Docker; DeepSeek is prepaid and hosted outside India, so neither is the production story. |
| Google's own Gemini SDK | A second adapter for one provider; the OpenAI-compatible endpoint keeps one code path for Gemini and Foundry. |
| JsonSchema.Net for validation | From v8 it ships under a maintenance-fee EULA; our schemas use about ten keywords, enforced in ~150 lines. The schemas stay standard JSON Schema, so a library can replace the validator later. |
| Salvage the valid fields of a failed answer | A field from an answer we rejected is a guess; the nurse types it instead. |

## Consequences
- Masking by shape finds a name only after a title or a lead phrase ("Mr.", "name is", "patient", "wife of"). A bare name with neither is masked only when the caller passes it in `KnownIdentifiers`, so every feature passes the patient's and bystanders' names it holds.
- Phones are found as digit runs with any separators, and as eight or more spoken digit words (speech-to-text output). A run of vital signs read out can look like a phone and be masked: that fails safe (the nurse types the value).
- Masking by shape over-masks (a word like "Amma" in a known name is masked everywhere); that costs a little accuracy, never privacy.
- The schema hint sent to the provider is advisory: providers differ in JSON-schema support, so our validator is the only check that counts.
- A value in a valid shape can still be made up (e.g. "sats 98" when none was said). The schema cannot catch that; AI1 adds a grounding check ("heard" must appear in the transcript, and its digits must match the value) and a deterministic reader cross-check.
- To check at the first live recording: that `gemini-3.6-flash` is an exact id on the free tier, and that Gemini's OpenAI-compatible endpoint accepts the schema keywords we send. If not, the fallback still holds (every call says "enter by hand").
- **Ledger, switch and budget (AI0 PR2), schema `ai`:** `ai.call` logs every gateway call whatever the outcome (ids, counts, tokens, cost, the names of suggested fields; never text); `ai.suggestion_review` records what the person who asked did with each suggested field; `ai.feature_switch` is the per-site kill switch, read on every call (no cache). All three are site tables under row-level security; the call log and the ledger are append-only for the runtime roles.
- The call log, the budget and the switch are read and written in short transactions of their own, not the feature's request transaction: a call row survives a feature that fails afterwards, no connection waits on the model, and a call the caller cancelled is still logged.
- Only the person who asked reviews a suggestion, and only for the fields that call suggested: the acceptance rate is an evaluation measure, so nobody else can write it.
- Features are **off** at a site until its admin switches them on (`Ai:FeaturesOnByDefault` = false). A switch reason is a code (incident, cost, evaluation, maintenance, other), never free text, because the change is audited.
- The daily token budget is a **soft cap**: calls in flight are not yet logged, so parallel calls from one person can pass the check together. The per-staff write rate limit and the per-call caps (input length, output tokens, two attempts) bound the overshoot to a few calls; a hard cap would need a lock held across the model call, which costs more than the overshoot. The per-person cap counts per site (a person who works at two sites has two allowances).
- Central roles reading acceptance rates across sites are not written to the audit log: the answer is counts per field, with no record or person in it.
- Real recordings wait for the Gemini key in the macOS Keychain (`gemini-api-key`); until then tests use fakes and replay files written by hand.
