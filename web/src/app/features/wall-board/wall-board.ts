import type { Schemas } from '../../core/api/api';
import type { StatusItem } from '../kit/status-chip';
import {
  type BoardItem,
  type BoardRow,
  type Need,
  boardRows,
  decisionOf,
  fitColumn,
  hasAlert,
  needs,
  openLong,
  rowStatus,
  splitStuck,
  urgency,
} from '../board/board';

export type WallBoardItem = Schemas['WallBoardItem'];

/** A board row on the TV: the same row the doctor's board uses, with no patient field, plus the "With" doctor's name. */
export interface WallRow extends BoardRow {
  withDoctor: string | null;
}

/**
 * The display-safe projection (`GET /wall-board`, ADR 0019 §10) as board rows, so the TV sorts, flags and times exactly as
 * the doctor's board does (one function, ADR 0019 §2). Name, age, sex and complaint are never sent, so they stay empty. A
 * row's key is its token and arrival time (the TV gets no arrival id).
 */
export function wallRows(items: WallBoardItem[], now: number): WallRow[] {
  const keyed = items.map((i, n) => ({ key: `${i.token}|${i.arrivedAt ?? `#${n}`}`, i }));
  const asBoard: BoardItem[] = keyed.map(({ key, i }) => ({
    arrivalId: key,
    token: i.token,
    zone: i.zone as BoardItem['zone'],
    arrivedAt: i.arrivedAt ?? undefined,
    waitingMinutes: i.waitingMinutes,
    timerState: i.timerState,
    nextRetriageDueAt: i.nextRetriageDueAt ?? null,
    stage: i.stage as BoardItem['stage'],
    status: i.status as BoardItem['status'],
    responsibleDoctorId: i.withDoctor ? key : null,
  }));
  // Every alert counts (a reason-free flag), so the TV's "Needs doctor now" and "+N more" match the board's.
  const rules = new Map(
    keyed
      .filter(({ i }) => !!i.rulesZone || i.alert)
      .map(({ key, i }) => [key, { reasons: [] as string[], serverZone: i.rulesZone }]),
  );
  const byKey = new Map(keyed.map(({ key, i }) => [key, i]));
  return boardRows(asBoard, [], rules, now).map((r) => {
    const i = byKey.get(r.arrivalId)!;
    return {
      ...r,
      // Fail safe: an arrival with no arrival time has an unknown wait, so it is flagged (never shown as fresh and on time).
      timer: i.arrivedAt ? r.timer : 'critical',
      doctorId: null,
      withDoctor: i.withDoctor ?? null,
      // The TV has only "admitted" or "other" (ADR 0025 §7): "admitted" waits for a bed; "other" has no words, so "Decided".
      decision: i.decision ? decisionOf(i.decision, i.decidedAt ?? '') : null,
    };
  });
}

/** A tile's status: up to two of the board chip's items, most urgent first, then "With" (quiet) when nothing needs action. */
export interface TileStatus {
  parts: Pick<StatusItem, 'tone' | 'icon' | 'short'>[];
  with: string | null;
  /** A Red kept on the wall though open over 24 h: "open 26 d · check" (ADR 0024 §1); else null. */
  open: string | null;
}

/** Two pills fit a tile read at 3–5 m; a third need is on the doctor's board and in "Needs doctor now". */
const TILE_PARTS = 2;

/**
 * One tile's status, read at 3–5 m: the doctor board's own chip items (`rowStatus`: same words, same tones, same order, the
 * most urgent tone first; ADR 0019 §2), so the TV can never read calmer than the board. The TV has no tooltip, so it shows the
 * top two items as pills rather than "+N". "With <doctor>" stays under them; alone (quiet) when nothing needs action.
 */
export function tileStatus(r: WallRow, now: number): TileStatus | null {
  const parts = rowStatus(r, now)
    .slice(0, TILE_PARTS)
    .map(({ tone, icon, short }) => ({ tone, icon, short }));
  const withWho = r.withDoctor ? `With ${r.withDoctor}` : r.seen ? 'With doctor' : null;
  const open = openLong(r);
  return parts.length || withWho || open ? { parts, with: withWho, open } : null;
}

/** "Needs doctor now" on the TV: the board's own list (no signs of life, rules more urgent, Red not seen, unknown zone). */
export const wallNeeds = (rows: WallRow[]): Need<WallRow>[] => needs(rows);

/** One marker in "Needs doctor now" with every token it applies to, in the list's order. */
export interface NeedGroup {
  kind: Need['kind'];
  rulesZone: string | null;
  /** Each token with its IST date when not today ("13 Nov", ADR 0024 §4), drawn smaller so it never reads as a token. */
  tokens: { token: string; day: string | null }[];
}

/**
 * "Needs doctor now" on the TV, one marker per kind ("▲ Red not seen 052 116 117"), so a busy shift's strip stays one line
 * and leaves the wall to the tiles; the order (most urgent kind first, then the list's own order) is kept. Rules more urgent
 * are grouped per rules zone.
 */
export function needGroups(list: Need<WallRow>[]): NeedGroup[] {
  const out: NeedGroup[] = [];
  for (const { row, kind } of list) {
    const rulesZone = kind === 'rules' ? (row.rulesZone ?? null) : null;
    const g = out.find((o) => o.kind === kind && o.rulesZone === rulesZone);
    const t = { token: row.token, day: row.tokenDay ?? null };
    if (g) g.tokens.push(t);
    else out.push({ kind, rulesZone, tokens: [t] });
  }
  return out;
}

/**
 * The wall's rows and how many are set aside as open over 24 h (ADR 0024 §1): those are no tile, not in "in department",
 * "too many to fit" or "Needs doctor now"; one line counts them. A Red or "no signs of life" arrival is never set aside.
 * A recorded death leaves the tiles too, counted on its own line (ADR 0027 §8).
 */
export function wallSplit(rows: WallRow[]): {
  current: WallRow[];
  stuck: number;
  deceased: number;
} {
  const { current, stuck, deceased } = splitStuck(rows);
  return { current, stuck: stuck.length, deceased: deceased.length };
}

/** A body still in the ED is no tile and not "in department" (ADR 0027 §8): one quiet line counts them. */
export const deceasedWallLine = (n: number) =>
  `${n} deceased · ${n === 1 ? 'body' : 'bodies'} in the ED · not counted above`;

/** The wall's one line for the arrivals set aside: who acts and what to do. */
export const stuckLine = (n: number) =>
  `${n} more open over 24 h, not counted · nurse in charge: check who has left`;

export type WallDensity = 'normal' | 'compact' | 'dense';

/** Tiles per row as the department fills: a TV cannot scroll, so the tiles get smaller rather than run off the screen. */
export function wallLayout(total: number): { cols: number; density: WallDensity } {
  if (total <= 30) return { cols: 5, density: 'normal' };
  if (total <= 48) return { cols: 6, density: 'compact' };
  return { cols: 7, density: 'dense' };
}

/** Quiet tiles past the cap go behind "+N more" (the board's own rule); a tile that needs action is never hidden. */
export function fitWall<R extends BoardRow>(rows: R[], cap: number): { shown: R[]; hidden: R[] } {
  if (rows.length <= cap) return { shown: rows, hidden: [] };
  const fit = fitColumn(rows, cap - 1);
  if (fit.shown.length <= cap - 1) return fit;
  // Action tiles alone overflow (D1): a TV cannot scroll, so a tile past the bottom edge would be hidden with nothing saying
  // so. The most urgent stay (critical, then late, then due soon; the board's order breaks ties) and the rest go behind
  // "+N more", which counts them (moreNote) and the wall says so. The shown tiles keep the board's order.
  const byUrgency = fit.shown
    .map((r, i) => ({ r, i, u: urgency(r) }))
    .sort((a, b) => a.u - b.u || a.i - b.i);
  const keep = new Set(byUrgency.slice(0, Math.max(0, cap - 1)).map((x) => x.r));
  return { shown: rows.filter((r) => keep.has(r)), hidden: rows.filter((r) => !keep.has(r)) };
}

/** The "+N more" tile's words: "none late" only when every hidden tile is quiet, else how many need action. */
export function moreNote<R extends BoardRow>(hidden: R[]): { text: string; action: number } {
  const action = hidden.filter(hasAlert).length;
  if (action === 0) return { text: 'more · none late', action };
  const critical = hidden.filter((r) => urgency(r) === 0).length;
  const text = `more · ${action} ${action === 1 ? 'needs' : 'need'} action`;
  return { text: critical ? `${text} · ${critical} critical` : text, action };
}

/**
 * Rows of tiles per group within `budget` rows of screen (`rows`: what the group needs; `keep`: rows its Red or action tiles
 * need, never cut). Rows come off the biggest quiet group first; Red keeps all its rows. The budget is measured on the TV.
 */
export function rowBudget(
  groups: { zone: string; rows: number; keep: number }[],
  budget: number,
): number[] {
  const out = groups.map((g) => g.rows);
  const floor = groups.map((g) =>
    g.zone === 'red' ? g.rows : Math.max(1, Math.min(g.keep, g.rows)),
  );
  const cut = (min: number[]) => {
    for (let used = out.reduce((a, b) => a + b, 0); used > budget; used--) {
      let pick = -1;
      out.forEach((r, i) => {
        if (r > min[i]! && (pick < 0 || r > out[pick]!)) pick = i;
      });
      if (pick < 0) break;
      out[pick]!--;
    }
  };
  cut(floor);
  // Still over (D1): rows that hold action tiles come off too, down to one row per group (its "+N more" tile counts them).
  // Red keeps every row.
  cut(groups.map((g) => (g.zone === 'red' ? g.rows : 1)));
  return out;
}
