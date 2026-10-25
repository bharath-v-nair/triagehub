---
status: accepted
date: 2026-10-25
---

# 0005 Offline: IndexedDB + outbox on the device, append-only triage records

## Context
Triage cannot stop when the hospital Wi-Fi drops. The nurse tablet (Galaxy Tab Active5, Android, Chrome) must register, triage and re-triage offline for at least 30 minutes, then sync without losing or duplicating anything. Several devices may change the same arrival while apart. Angular's service worker caches the app and GET responses only: no offline writes, replay or conflict handling. Background Sync works only on Chrome for Android.

## Decision
- **App shell** cached by the Angular service worker, so the app opens with no network.
- **Local store: IndexedDB via Dexie** (Apache-2.0). Holds the open arrivals for the device's site, the current rule version, and the outbox. `navigator.storage.persist()` requested so the browser does not evict it.
- **Outbox:** every write is a command (`RegisterArrival`, `RecordTriage`, `RecordDisposition`, …) saved locally first with a client-made **UUIDv7 id that doubles as the idempotency key**. A sync worker sends commands in order when online (on reconnect, on focus, every 15 s, and via Background Sync where available). The server stores each key once; a resend returns the first result. No duplicates, whatever the retry.
- **Triage is append-only.** A triage or re-triage is a new record, never an edit. "Current zone" = the latest confirmed triage by clinical time. Two devices triaging the same patient offline both keep their record; nothing is overwritten, so most conflicts disappear.
- **Suggested zone works offline:** the device evaluates the same versioned rule set the server uses (ADR 0007). The server re-evaluates on sync and flags any mismatch for safety review.
- **The few real conflicts** (two different dispositions; demographics edited on two devices) are not auto-merged: the later one is stored, the pair is flagged on the sync status screen (S19) for a person to resolve, and the audit keeps both.
- **Two times on every record:** device time (when it happened) and server receive time. Clock skew over 2 minutes is flagged; reports use device time.
- **Shared devices:** sign-out never deletes unsynced outbox items; synced patient data is pruned from the device after 12 hours. At-rest protection relies on Android device encryption + MDM (Knox), noted in the threat model.
- **Same path for cold starts:** when the hosted demo API is waking (ADR 0004), the app is simply offline for a minute.

## Considered options
| Option | Why not |
|---|---|
| Online only | Fails the core clinical requirement. |
| Service worker + Background Sync only | GET caching only; Background Sync is Chrome Android only and gives no conflict handling. |
| PowerSync / ElectricSQL / RxDB premium | Ready-made sync, but licence (PowerSync FSL) or paid plugins, and less to defend in interview. |
| CouchDB/PouchDB replication | A second database type to run at KSDC for one feature. |
| CRDTs (Automerge, Yjs) | Built for collaborative editing; append-only records already remove most conflicts. |

## Consequences
- Rules must run in both C# and the browser (drives ADR 0007).
- The sync status screen (S19) and offline chaos tests (duplicates, out-of-order, conflicts, 30-minute cut) are required, not optional.
- Every write API takes an idempotency key; this is an API contract rule in `docs/lld/phase-1.md`.

## Defending it (likely drill-downs)
- *How do you avoid double registration on retry?* Client-made idempotency key, unique on the server, resend returns the stored result.
- *What if two nurses triage the same patient offline?* Both records are kept; the latest by clinical time is current; the history shows both.
- *What about device clocks?* Both times stored, skew flagged; ordering on the server never relies on device time alone.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- `navigator.storage.persist()` is a request, not a guarantee (installing the PWA helps but doesn't ensure it). The app checks `navigator.storage.persisted()`, shows "storage not protected" on the device-health view (S7) when denied, handles `QuotaExceededError`, and treats the device store as a queue, never a backup: the server is the record. Dexie 4.4 (Apache-2.0).
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
