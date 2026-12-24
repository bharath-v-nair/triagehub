import type { LiveState } from '../../core/live/live-connection';

/** One row of the display feed (DisplayTokenChanged): token, zone, state. Never a name or an arrival id. */
export interface DisplayChange {
  version?: number;
  token?: string;
  zone?: string | null;
  state?: string;
}
export interface DisplaySnapshot {
  feedVersion?: number;
  queues?: { zone?: string | null; tokens?: string[] }[];
  withDoctor?: string[];
}
interface Place {
  zone: string | null;
  state: string;
}
export interface DisplayBoard {
  version: number | null;
  tokens: Map<string, Place>;
}
export interface Panels {
  triage: string[];
  yellow: string[];
  green: string[];
  withDoctor: string[];
}
/** `unpaired`: the server does not know this browser as a device, so it may pair. `denied`: another kind of device. */
export type DisplayFeedState = 'loading' | 'ok' | 'offline' | 'error' | 'unpaired' | 'denied';

/** Fewer than this many rows from /display/changes means the display is up to date. */
export const CHANGES_PAGE = 500;
/** Polling keeps the data fresh every 10 s; past this without a live hub or a good catch-up, it is not live. */
export const STALE_MS = 20_000;

export function fromSnapshot(s: DisplaySnapshot): DisplayBoard {
  const tokens = new Map<string, Place>();
  for (const q of s.queues ?? [])
    for (const t of q.tokens ?? []) tokens.set(t, { zone: q.zone ?? null, state: 'waiting' });
  for (const t of s.withDoctor ?? []) tokens.set(t, { zone: null, state: 'with_doctor' });
  return { version: s.feedVersion ?? null, tokens };
}

/** Sets each token's place from changes newer than the board; only token, zone and state are kept. */
export function applyChanges(b: DisplayBoard, changes: DisplayChange[]): DisplayBoard {
  const tokens = new Map(b.tokens);
  let version = b.version;
  for (const c of changes) {
    if (!c) continue;
    if (version !== null && c.version !== undefined && c.version <= version) continue;
    if (c.version !== undefined) version = c.version;
    if (typeof c.token !== 'string' || !c.token) continue;
    if (c.state === 'removed') tokens.delete(c.token);
    else tokens.set(c.token, { zone: c.zone ?? null, state: c.state ?? 'waiting' });
  }
  return { version, tokens };
}

const byToken = (a: string, b: string) => {
  const stub = Number(a.includes('-')) - Number(b.includes('-'));
  return stub || a.localeCompare(b, 'en', { numeric: true });
};

/**
 * The public lists (ADR 0016): waiting for triage, Yellow and Green waiting, and one neutral "with doctor" line. Red has
 * no list. A token the client cannot place (unknown state, or a zone with no public queue) shows as waiting for triage,
 * so it is never hidden (LLD §4.7).
 */
export function panels(b: DisplayBoard): Panels {
  const p: Panels = { triage: [], yellow: [], green: [], withDoctor: [] };
  for (const [token, { zone, state }] of b.tokens) {
    if (state === 'with_doctor') p.withDoctor.push(token);
    else if (state === 'waiting' && (zone === 'yellow' || zone === 'green')) p[zone].push(token);
    else p.triage.push(token);
  }
  for (const list of Object.values(p)) list.sort(byToken);
  return p;
}

export function pageOf(list: string[], perPage: number, tick: number) {
  const pages = Math.max(1, Math.ceil(list.length / perPage));
  const page = (tick % pages) + 1;
  return { items: list.slice((page - 1) * perPage, page * perPage), page, pages };
}

/** Old data must never look current: not live once the device is offline, a read failed, or nothing fresh for 20 s. */
export function isStale(s: {
  feed: DisplayFeedState;
  live: LiveState;
  lastGoodAt: number | null;
  now: number;
}): boolean {
  if (s.feed !== 'ok' || s.live === 'offline') return true;
  if (s.live === 'live') return false;
  return s.lastGoodAt === null || s.now - s.lastGoodAt > STALE_MS;
}
