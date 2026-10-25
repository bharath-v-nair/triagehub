---
status: accepted
date: 2026-10-25
---

# 0010 Live updates: SignalR push of small changes, catch-up by version on reconnect

## Context
The zone board, re-triage list, waiting-room display and ops view must update within a couple of seconds of a triage. About 56 site devices plus central laptops. Peak load is about 25 requests/second; constant polling by every screen would add a large share of that.

## Decision
- **ASP.NET Core SignalR** (built in, free) over WebSockets, with SignalR's automatic fallback to long polling.
- **Groups per site and view** (`site:{id}:board`, `site:{id}:display`, `central:overview`); the server adds a connection to groups from its claims (ADR 0009), never from what the client asks.
- **Push small changes, not screens:** "arrival A, zone Yellow → Red, version 1043". The client updates its store; full lists are fetched only on first load.
- **Catch-up by version:** each site has a monotonically increasing change number. After a reconnect the client asks "changes since 1043"; if too far behind, it reloads the list. No missed update after a network drop.
- **Sent after commit:** the outbox dispatcher (ADR 0002) publishes to SignalR only after the database commit, so screens never show an uncommitted change.
- **Waiting-room display** shows tokens only; its messages carry no names (separate payload type).
- **One API instance needs no backplane.** For more than one instance: PostgreSQL LISTEN/NOTIFY or a Redis backplane (decided if ever needed).
- **Fallback:** if WebSockets are blocked (hospital proxy, Cloudflare proxy on the hosted demo), screens poll the change feed every 10 s and show "updates every 10 s" in the status chip.

## Considered options
| Option | Why not |
|---|---|
| Polling only | Simple, but ~56 devices every 5 s ≈ 11 req/s, nearly half the real peak, and slower updates. |
| Server-Sent Events | One-way push is enough, but SignalR adds groups, reconnect and fallback for free in .NET. |
| Azure SignalR Service / Web PubSub | Paid managed service; not at KSDC. |

## Consequences
- The load tests include connected SignalR clients, not just HTTP requests.
- The ops view (S7) shows connected clients and reconnect counts.

## Defending it (likely drill-downs)
- *What if a device misses messages while offline?* Version-based catch-up on reconnect.
- *Scaling out?* Sticky sessions plus a backplane; not needed at this load.
- *Why not push the whole board?* Bandwidth on hospital Wi-Fi and render cost on tablets; deltas are small and idempotent by version.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- Same-origin WebSockets work on the Mac demo and in production. On the hosted demo, a cookie is not sent on a direct cross-site call to `*.onrender.com`, and Pages Function WebSocket proxying is unproven: a build-step spike tests it; fallback is 10 s polling of the change feed there, shown in the status chip.
- k6 has no SignalR client: load tests script the SignalR JSON hub protocol (negotiate, handshake, framed messages) over k6 WebSockets.
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
