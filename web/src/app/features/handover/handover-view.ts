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
export const MAX_LINES = 6;

/** A sentence the assistant picked. It goes to the next nurse only when a person ticks it. */
export interface Line extends Kept {
  id: string;
  /** Its call and its name there, for the suggestion ledger; none on an approved sheet. */
  callId?: string | null;
  field?: string;
  kept: boolean;
}

/** What the person adds for one patient. */
export interface Entry {
  note: string;
  /** New open items, one on each line. */
  items: string;
  closed: readonly string[];
  lines: readonly Line[];
  /** The notes as they are now have been read by the assistant. */
  read: boolean;
  /** What to say about the sentences: removed ones, or why there are none. */
  said: string;
}

export const EMPTY: Entry = { note: '', items: '', closed: [], lines: [], read: false, said: '' };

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
  const kept = entry.lines.filter((l) => l.kept);
  if (kept.length > MAX_LINES) return `More than ${MAX_LINES} ticked sentences.`;
  if (kept.some((l) => (l.edited?.trim().length ?? 0) > MAX_LINE))
    return `A sentence in your words is longer than ${MAX_LINE} characters.`;
  return null;
}

/** A sentence that the person ticked or wrote in their own words. */
const mine = (l: Line): boolean => l.kept || !!l.edited?.trim();

/** The person typed or ticked something. */
export const touched = (e: Entry): boolean =>
  !!(e.note.trim() || e.items.trim() || e.closed.length || e.lines.some(mine));

const REMOVED = (n: number) =>
  n === 0
    ? ''
    : `${n} ${n === 1 ? 'sentence was' : 'sentences were'} not shown: not found in the records, or not allowed.`;

/** The entry with the answer of a run in it. What the person typed or ticked stays. */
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
  const before = entry.lines.filter(mine);
  const known = (l: Kept) => before.some((b) => b.source === l.source && b.quote === l.quote);
  return {
    ...entry,
    read: run.outcome === 'lines' || run.outcome === 'nothing_to_read',
    lines: [
      ...before,
      ...run.lines
        .filter((l) => !known(l))
        .map((l) => ({
          ...l,
          id: `${run.callId}/${l.id}`,
          callId: run.callId,
          field: l.id,
          kept: false,
        })),
    ],
    said,
  };
}

/**
 * The entries on a newer draft (a record changed). Typed text stays. A sentence stays only when its own record is still
 * there, word for word: the ids of the facts can have moved, but a tick never moves to another record. `lost` is what a
 * person wrote or ticked and no longer has a place.
 */
export function rebase(
  old: Draft,
  now: Draft,
  entries: ReadonlyMap<string, Entry>,
): { entries: Map<string, Entry>; changed: Set<string>; lost: string[] } {
  const next = new Map<string, Entry>();
  const changed = new Set(
    now.left.filter((l) => !old.left.some((o) => o.id === l.id)).map((l) => l.id),
  );
  const lost: string[] = [];
  const same = (a: Fact, b: Fact) =>
    a.label === b.label && a.at === b.at && flat(a.text) === flat(b.text);
  const words = (l: Line) => l.edited?.trim() || l.quote;
  for (const p of old.patients) {
    const e = entries.get(p.arrivalId) ?? EMPTY;
    const name = `${p.token} ${p.displayName}`;
    const newer = now.patients.find((n) => n.arrivalId === p.arrivalId);
    if (!newer) {
      const typed = [e.note.trim(), ...newItems(e), ...e.lines.filter(mine).map(words)].filter(
        Boolean,
      );
      lost.push(
        `${name} is not on this sheet now${typed.length ? `. You had: ${typed.join('; ')}` : ''}`,
      );
      continue;
    }
    if (JSON.stringify(p) !== JSON.stringify(newer)) changed.add(p.arrivalId);
    const lines: Line[] = [];
    for (const l of e.lines) {
      const was = p.facts.find((f) => f.id === l.source);
      const fact = was && newer.facts.find((f) => same(f, was));
      if (fact) lines.push({ ...l, source: fact.id });
      else if (mine(l))
        lost.push(`${name}: the record of this sentence changed. You had: ${words(l)}`);
    }
    const carried = new Set(newer.carried.map((c) => c.id));
    const unread = newer.facts.some((f) => f.freeText && !p.facts.some((o) => same(o, f)));
    next.set(p.arrivalId, {
      ...e,
      lines,
      closed: e.closed.filter((id) => carried.has(id)),
      read: e.read && !unread,
    });
  }
  for (const p of now.patients)
    if (!old.patients.some((o) => o.arrivalId === p.arrivalId)) changed.add(p.arrivalId);
  return { entries: next, changed, lost };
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

/** What the person did with each sentence, for the suggestion ledger: one review for each call. */
export function reviews(entries: Iterable<Entry>) {
  const calls = new Map<string, { field: string; decision: string }[]>();
  for (const l of [...entries].flatMap((e) => e.lines)) {
    if (!l.callId || !l.field) continue;
    const decision = !l.kept ? 'rejected' : l.edited?.trim() ? 'edited' : 'accepted';
    calls.set(l.callId, [...(calls.get(l.callId) ?? []), { field: l.field, decision }]);
  }
  return [...calls].map(([callId, fields]) => ({ callId, fields }));
}

/** A patient of an approved sheet, as the same card shows it. */
export const storedEntry = (p: Sheet['content']['patients'][number]): Entry => ({
  ...EMPTY,
  note: p.note ?? '',
  items: p.newItems.join('\n'),
  closed: p.closedItems,
  lines: p.lines.map((l, i) => ({ ...l, id: `line${i + 1}`, kept: true })),
});
