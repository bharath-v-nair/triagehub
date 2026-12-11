---
status: accepted
date: 2026-10-25
---

# 0013 AI: never in triage decisions, de-identified data only, providers behind one interface

## Context
Phase 4 adds AI features. Health data in India falls under the DPDP Act; identifiable data should stay in India. Clinical safety rules out AI choosing or changing a zone. Spend rule: AI is the only paid item allowed, demo only, prepaid with no auto-recharge; never Azure.

## Decision
- **Hard boundaries:** no AI suggests, changes or ranks a zone or treatment. Identifiable patient data never goes to an external AI API; external calls use synthetic or de-identified data only. A production deployment would need an India-hosted model under contract.
- **One abstraction: Microsoft.Extensions.AI (`IChatClient`, `IEmbeddingGenerator`)**, so providers swap by configuration:
  - development: local models via Ollama on the Mac;
  - hosted synthetic demo: DeepSeek API, prepaid, capped;
  - Azure OpenAI / Foundry adapter written for the production story, not run.
- **Speech-to-text (Malayalam):** chosen by testing 10 sample clips for word error rate (candidates Sarvam AI, Google Speech-to-Text, ElevenLabs Scribe, Bhashini), behind its own interface.
- **Guardrails on every call:** PII redaction before the call, prompt-injection checks on retrieved text, refusal of clinical decisions, output checks; text-to-SQL runs as a read-only role over allow-listed de-identified views with row limits.
- **Evaluations:** small offline sets per feature (golden questions, speech error rate, SQL correctness) run in CI or on demand; cost and latency per feature shown on the ops view.
- **Candidate features** (final cut at the Phase 4 design step): Malayalam voice registration; plain-English questions over the de-identified copy; role-aware help assistant over G.O. 998/2020, SOPs and the user guide (with citations); data-quality anomaly flags; shift-handover summary; draft commentary for the monthly DHS/DME report. Optional: crowding forecast (ML.NET, local).

## Considered options
| Option | Why not |
|---|---|
| AI-suggested zones | Unsafe and unvalidated; the trial tests the rule-based system. |
| Azure OpenAI / Foundry live | Costs money (previous ₹490 surprise); kept as written code only. |
| Our own provider interface | Microsoft.Extensions.AI already is that interface, with middleware for logging and caching. |

## Defending it (likely drill-downs)
- *How do you stop PII reaching the model?* Redaction before the call, de-identified views only, and tests with planted PII.
- *How do you know the assistant is right?* Golden question sets with expected citations, run before each release.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- Microsoft.Extensions.AI is GA (10.11, MIT). Ollama connects through **OllamaSharp** (the Microsoft Ollama package is deprecated); DeepSeek through the OpenAI adapter with DeepSeek's base URL. Tool calling and JSON-schema output vary by provider/model, so every structured response is validated and rejected if invalid.
- 12 Dec 2026: the provider list (Ollama, DeepSeek, "never Azure") is superseded by ADR 0029 (Gemini free tier for the synthetic pilot; Azure AI Foundry and Azure AI Speech in Central India for production). The hard boundaries above are unchanged.
