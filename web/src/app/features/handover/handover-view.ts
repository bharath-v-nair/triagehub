import type { Schemas } from '../../core/api/api';
import { dayTime } from '../research/research-view';

export type Draft = Schemas['HandoverDraft'];
export type Patient = Schemas['HandoverPatient'];
export type Fact = Patient['facts'][number];
export type Run = Schemas['HandoverLines'];
export type Kept = Schemas['HandoverKeptLine'];
export type Latest = Schemas['HandoverLatest'];
export type Sheet = Latest['sheets'][number];

export const MAX_NOTE = 500;
export const MAX_ITEM = 200;
export const MAX_ITEMS = 10;
export const MAX_LINE = 400;

/** A sentence the assistant picked. It goes to the next nurse only when a person ticks it. */
export interface Line extends Kept {
  /** Its name in the suggestion ledger; none on an approved sheet. */
  id: string;
  kept: boolean;
}

/** What the person adds for one patient. */
export interface Entry {
  note: string;
  /** New open items, one on each line. */
  items: string;
  closed: readonly string[];
  lines: readonly Line[];
  callId: string | null;
  /** What to say about the sentences: removed ones, or why there are none. */
  said: string;
}

export const EMPTY: Entry = { note: '', items: '', closed: [], lines: [], callId: null, said: '' };

export const AREAS = [
  { id: 'all', label: 'All areas' },
  { id: 'red', label: 'Red area' },
  { id: 'yellow', label: 'Yellow area' },
  { id: 'green', label: 'Green area' },
  { id: 'triage_desk', label: 'Triage desk' },
] as const;

const DAY = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' });
const TIME = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  hour: '2-digit',
  minute: '2-digit',
});

/** Today only the time: the date on every row hides the one row that is from yesterday. */
export function shortTime(iso: string, now = Date.now()): string {
  const at = new Date(iso);
  return DAY.format(at) === DAY.format(now) ? TIME.format(at) : dayTime(iso);
}

export const areaNames = (areas: readonly string[]): string =>
  areas.map((a) => AREAS.find((x) => x.id === a)?.label ?? a).join(', ');

export const PARTS = [
  { id: 'situation', label: 'Situation' },
  { id: 'background', label: 'Background' },
  { id: 'assessment', label: 'Assessment' },
] as const;

const MISSING: Readonly<Record<string, string>> = {
  triage: 'triage',
  complaint: 'complaint',
  doctor_note: "doctor's note",
  diagnosis: 'provisional diagnosis',
  respiratoryRate: 'respiratory rate',
  spo2: 'SpO₂',
  heartRate: 'heart rate',
  systolicBp: 'systolic BP',
  temperatureC: 'temperature',
  avpu: 'AVPU',
};

export const missingText = (missing: readonly string[]): string =>
  missing.map((m) => MISSING[m] ?? m.replaceAll('_', ' ')).join(', ');

/** The words of an open point, and the words before its time. An unknown kind is shown under its own name. */
const TO_DO: Readonly<Record<string, readonly [string, string?]>> = {
  no_signs_of_life: ['Doctor confirms the death', 'arrived'],
  alert: ['Answer the alert on the board'],
  triage: ['Triage', 'waiting since'],
  doctor: ['First doctor visit', 'waiting since'],
  retriage: ['Re-triage', 'due'],
  hall_check: ['Look for the patient in the hall', 'last called'],
  mlc: ['Decide if it is a medico-legal case'],
  bed: ['Move to the bed', 'admitted'],
  leave: ['Close the visit', 'decided'],
  near_24h: ['24 hours in the department', 'at'],
};

export function toDoText(t: Patient['toDo'][number]): string {
  const [what, before = ''] = TO_DO[t.kind] ?? [t.kind.replaceAll('_', ' ')];
  return t.at ? `${what}, ${before} ${shortTime(t.at)}`.replace('  ', ' ') : what;
}

/** Same rule as the server: runs of white space are one space. */
const flat = (text: string) => text.replace(/\s+/g, ' ').trim();

/** The text of a fact cut at the picked sentences, so that they can be marked where they stand. */
export function pieces(
  fact: Fact,
  lines: readonly Line[],
): { text: string; line: 'kept' | 'offered' | null }[] {
  const text = flat(fact.text);
  const marks = lines
    .filter((l) => l.source === fact.id)
    .map((l) => ({ from: text.indexOf(l.quote), size: l.quote.length, kept: l.kept }))
    .filter((m) => m.from >= 0)
    .sort((a, b) => a.from - b.from);
  const out: ReturnType<typeof pieces> = [];
  let at = 0;
  for (const m of marks) {
    if (m.from < at) continue;
    if (m.from > at) out.push({ text: text.slice(at, m.from), line: null });
    out.push({ text: text.slice(m.from, m.from + m.size), line: m.kept ? 'kept' : 'offered' });
    at = m.from + m.size;
  }
  if (at < text.length) out.push({ text: text.slice(at), line: null });
  return out;
}

export const newItems = (entry: Entry): string[] =>
  entry.items
    .split('\n')
    .map((i) => i.trim())
    .filter(Boolean);

/** What stops this entry from being approved, or null. */
export function entryProblem(entry: Entry): string | null {
  const items = newItems(entry);
  if (entry.note.trim().length > MAX_NOTE) return `The note is longer than ${MAX_NOTE} characters.`;
  if (items.length > MAX_ITEMS) return `More than ${MAX_ITEMS} new items.`;
  if (items.some((i) => i.length > MAX_ITEM))
    return `An item is longer than ${MAX_ITEM} characters.`;
  return null;
}

/** The person typed or ticked something. */
export const touched = (e: Entry): boolean =>
  !!(e.note.trim() || e.items.trim() || e.closed.length || e.lines.some((l) => l.kept));

const REMOVED = (n: number) =>
  n === 0
    ? ''
    : `${n} ${n === 1 ? 'sentence was' : 'sentences were'} not shown: not found in the records, or not allowed.`;

/** The entry with the answer of a run in it. What the person typed stays. */
export function withRun(entry: Entry, run: Run): Entry {
  const said =
    run.outcome === 'unavailable'
      ? 'No sentences: the assistant did not answer. Read the notes on the left.'
      : run.outcome === 'nothing_to_read'
        ? 'There are no notes to read.'
        : run.outcome !== 'lines'
          ? ''
          : [run.lines.length ? '' : 'No sentence was picked.', REMOVED(run.removed.length)]
              .filter(Boolean)
              .join(' ');
  return {
    ...entry,
    callId: run.callId,
    lines: run.lines.map((l) => ({ ...l, kept: false })),
    said,
  };
}

/**
 * The entries on a newer draft (a record changed). Typed text stays. A sentence stays when its record still has it: the
 * ids of the facts can have moved. `lost` is the typed text of patients who are no longer on the sheet.
 */
export function rebase(
  old: Draft,
  now: Draft,
  entries: ReadonlyMap<string, Entry>,
): { entries: Map<string, Entry>; changed: Set<string>; lost: string[] } {
  const next = new Map<string, Entry>();
  const before = new Map(old.patients.map((p) => [p.arrivalId, JSON.stringify(p)]));
  for (const p of now.patients) {
    const e = entries.get(p.arrivalId);
    if (!e) continue;
    const carried = new Set(p.carried.map((c) => c.id));
    const lines = e.lines.flatMap((l) => {
      const fact = p.facts.find((f) => f.id[0] === l.source[0] && flat(f.text).includes(l.quote));
      return fact ? [{ ...l, source: fact.id }] : [];
    });
    next.set(p.arrivalId, { ...e, lines, closed: e.closed.filter((id) => carried.has(id)) });
  }
  const here = new Set(now.patients.map((p) => p.arrivalId));
  return {
    entries: next,
    changed: new Set(
      now.patients
        .filter((p) => before.get(p.arrivalId) !== JSON.stringify(p))
        .map((p) => p.arrivalId),
    ),
    lost: old.patients.flatMap((p) => {
      const e = entries.get(p.arrivalId);
      const typed = e ? [e.note.trim(), ...newItems(e)].filter(Boolean) : [];
      return here.has(p.arrivalId) || !typed.length
        ? []
        : [`${p.token} ${p.displayName}: ${typed.join('; ')}`];
    }),
  };
}

export function approval(
  draft: Draft,
  entries: ReadonlyMap<string, Entry>,
  closedLeft: readonly string[],
): Schemas['ApproveHandover'] {
  return {
    areas: draft.areas.join(','),
    fingerprint: draft.fingerprint,
    preparedAt: draft.preparedAt,
    patients: draft.patients.flatMap((p) => {
      const e = entries.get(p.arrivalId);
      if (!e || !touched(e)) return [];
      return [
        {
          arrivalId: p.arrivalId,
          note: e.note.trim(),
          newItems: newItems(e),
          closedItems: [...e.closed],
          lines: e.lines
            .filter((l) => l.kept)
            .map(({ part, source, quote, edited }) => ({
              part,
              source,
              quote,
              edited: edited?.trim() || null,
            })),
        },
      ];
    }),
    closedLeft: [...closedLeft],
  };
}

/** What the person did with each sentence, for the suggestion ledger. */
export const reviews = (entries: Iterable<Entry>) =>
  [...entries]
    .filter((e) => e.callId && e.lines.length)
    .map((e) => ({
      callId: e.callId!,
      fields: e.lines.map((l) => ({
        field: l.id,
        decision: !l.kept ? 'rejected' : l.edited?.trim() ? 'edited' : 'accepted',
      })),
    }));

/** A patient of an approved sheet, as the same card shows it. */
export const storedEntry = (p: Sheet['content']['patients'][number]): Entry => ({
  ...EMPTY,
  note: p.note ?? '',
  items: p.newItems.join('\n'),
  closed: p.closedItems,
  lines: p.lines.map((l, i) => ({ ...l, id: `line${i + 1}`, kept: true })),
});
