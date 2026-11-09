import type { Schemas } from '../../core/api/api';
import {
  type BoardItem,
  type BoardRow,
  type Need,
  boardRows,
  fitColumn,
  needs,
  retriageNote,
  waitState,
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
    };
  });
}

/** A tile's status line; `rules` puts the "↑ Rules say <zone>" chip before the words. */
export interface TileStatus {
  text: string;
  hot: boolean;
  rules?: string;
}

/**
 * One short line per tile, read at 3–5 m, most urgent first (wall board mockup): Red not seen (or, for a lower zone, "Rules say
 * Red · not seen": never worded as if the patient were in Red), a late (re-)triage, a late wait, a (re-)triage due soon, a wait
 * near its target, then "With". Every hot line is violet with words (ADR 0019 §4); null when nothing needs saying.
 */
export function tileStatus(r: WallRow, now: number): TileStatus | null {
  const w = waitState(r);
  const late = w.level === 'over' || w.level === 'critical';
  if (r.rulesZone === 'red' && !r.seen) return { text: 'not seen', hot: true, rules: 'red' };
  if (r.zone === 'red' && !r.seen)
    return { text: late ? `Red not seen · ${w.over} min over` : 'Red not seen', hot: true };
  const rt = retriageNote(r, now);
  const what = r.zone ? 're-triage' : 'triage';
  const min = r.dueAt ? Math.abs(Math.round((Date.parse(r.dueAt) - now) / 60_000)) : null;
  const mins = min === null || Number.isNaN(min) ? '' : ` ${min} min`;
  if (rt && rt.state !== 'due-soon') return { text: `${what} late${mins}`, hot: true };
  if (late) return { text: `${w.over} min over target`, hot: true };
  if (rt) return { text: mins ? `${what} in${mins}` : `${what} due soon`, hot: true };
  if (w.level === 'due' && w.target)
    return { text: `${w.target - w.min} min to target`, hot: true };
  if (r.withDoctor) return { text: `With ${r.withDoctor}`, hot: false };
  if (r.seen) return { text: 'With doctor', hot: false };
  return null;
}

/** "Needs doctor now" on the TV: the board's own list (no signs of life, rules more urgent, Red not seen, unknown zone). */
export const wallNeeds = (rows: WallRow[]): Need<WallRow>[] => needs(rows);

export type WallDensity = 'normal' | 'compact' | 'dense';

/** Tiles per row as the department fills: a TV cannot scroll, so the tiles get smaller rather than run off the screen. */
export function wallLayout(total: number): { cols: number; density: WallDensity } {
  if (total <= 30) return { cols: 5, density: 'normal' };
  if (total <= 48) return { cols: 6, density: 'compact' };
  return { cols: 7, density: 'dense' };
}

/** Quiet tiles past the cap go behind "+N more" (the board's own rule); a tile that needs action is never hidden. */
export function fitWall<R extends BoardRow>(rows: R[], cap: number): { shown: R[]; hidden: R[] } {
  return rows.length <= cap ? { shown: rows, hidden: [] } : fitColumn(rows, cap - 1);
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
  for (let used = out.reduce((a, b) => a + b, 0); used > budget; used--) {
    let pick = -1;
    out.forEach((r, i) => {
      if (r > floor[i]! && (pick < 0 || r > out[pick]!)) pick = i;
    });
    if (pick < 0) break;
    out[pick]!--;
  }
  return out;
}
