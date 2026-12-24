---
status: accepted
date: 2026-10-29
---

# 0018 GET /board: how the Board reads open arrivals, and alerts on reload

## Context
The S5 board calls `GET /board` (OpenAPI, LLD §6), which was never built. ADR 0015 B8 says the Board reads through the Triage and Registration contracts. An arrival has no `triage.arrival_state` row until its first triage, `/seen` or disposition (LLD §4.3), so "open" (not closed) needs every registered arrival of the site minus those whose state is closed: a join of `registration.arrival` and `triage.arrival_state`. Neither existing contract could answer that without listing every arrival the site ever had. Separately, a `TriageAlert` reached a workstation only through the change feed, so a board opened after the alert (new sign-in, second PC, cleared storage) did not show "more urgent" (PR #21 review, blocking).

## Decision
- **Triage contract `IOpenArrivals.ListAsync(site, now)`**: every arrival of the site without a closed state, with zone, stage, status, re-triage timer, main complaint and the latest triage's alert. Fail safe: an arrival leaves the board only when its state is `closed`.
- **Amends ADR 0002 ("no module reads another's tables") with one scoped exception:** this query in Triage reads `registration.arrival` (id, site, brought-dead flag only, no identifying field), read-only, in the request transaction under the same row-level security. Triage already depends on Registration, so the read goes the way the module references already go. Reason: the alternatives either lag (a state row made from `ArrivalRegistered`, or a projection, both one dispatcher cycle behind, so a just-registered arrival is briefly missing from the board) or need a window that hides walk-outs. No other cross-schema read is allowed by this; the projection below replaces it when the query gets slow.
- **Registration contract `IArrivals.ListCardsAsync(ids)`**: token, display name ("Unknown male ~40" for an unknown patient), age, sex, arrival time and version. Identifying: never logged or put in an event.
- **Board** joins the two, orders not triaged (or an unknown zone) first, then Red, Yellow, Green, Black, longest wait first within a zone; `?zone=` keeps arrivals with no zone. Nurses and doctors of the site only (the patient view's readers); everyone else 403.
- **`BoardItem.alert`** = the latest triage's alert (`triageId`, `reasons`, `confirmedZone`, `serverZone`) or null, recomputed from the stored triage with the same rule as the `TriageAlert` change (one function). The web keeps the union of feed alerts and these.
- **`TriageAlertChange.stubToken`**: the slip's token of an unmatched stub triage, so the board can name it.

## Considered options
- Board-owned projection (`board.open_arrival`, kept by outbox handlers): the clean CQRS read model, but lags registration by a dispatcher cycle and needs a backfill; worth it when the board query gets slow. Later step.
- A window ("arrivals in the last N hours", as the display's 24 h): rejected; a walk-out must stay until a doctor records "absconded".
- Board SQL straight into both schemas: rejected by ADR 0015 B8 (the Board reads through contracts); the one exception above lives in the module that owns "open".
- A state row made by Triage from `ArrivalRegistered`: removes the join, but the outbox handler runs a dispatcher cycle after registration, and existing arrivals need a backfill.

## Consequences
- One contract query per board load; cost grows with the site's arrivals until the projection exists (the `registration.arrival (site_id, token_day, token)` index covers the site filter for the trial).
- An alert from an older, late-synced triage that is not the latest shows only from the feed, not after a reload.

## Change, 24 Dec 2026: open arrivals by index
The cost that grew with history arrived: at 120 days of data each board load read a hospital's whole history (`docs/nfr.md`, "Where it breaks first").
- `triage.arrival_without_state` holds the arrivals with no state row. Triggers on `registration.arrival` and `triage.arrival_state` keep it in the writer's own transaction, so it cannot lag, which was the reason against a projection above.
- The query starts from that table and from the open states. The rule is the same: an arrival leaves the board only when its state is `closed`. If a state row is ever deleted, the arrival returns to the table.
- The exception to ADR 0002 grows by one trigger, owned by Triage, on `registration.arrival`, and by the arrival time, which the query now sorts by. Arrivals of the same minute had no fixed order before; now the id decides.
- Not closed: the app's own database role could change the table within its site, because the triggers run with the writer's rights. No code does it; `OpenArrivalsTests` holds the query that finds a difference.
- Cost: two small extra writes per arrival. Rejected: an index on a "closed" flag in `registration.arrival`, because Registration would then keep a clinical state (ADR 0015 B8).
