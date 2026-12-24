import { describe, expect, it } from 'vitest';
import {
  type Draft,
  EMPTY,
  type Entry,
  type Patient,
  type Run,
  approval,
  entryProblem,
  missingText,
  pieces,
  rebase,
  reviews,
  shortTime,
  toDoText,
  withRun,
} from './handover-view';

const note = (id: string, text: string): Patient['facts'][number] => ({
  id,
  part: 'background',
  label: "Doctor's note",
  text,
  at: '2026-12-24T04:30:00Z',
  freeText: true,
});
const patient = (id: string, patch: Partial<Patient> = {}): Patient => ({
  arrivalId: id,
  token: `T-${id}`,
  displayName: `Patient ${id}`,
  ageYears: 40,
  sex: 'male',
  zone: 'yellow',
  arrivedAt: '2026-12-24T04:00:00Z',
  facts: [note('N1', 'Chest pain? No. Troponin  sent.')],
  missing: [],
  toDo: [],
  carried: [],
  ...patch,
});
const draft = (patients: Patient[]): Draft => ({
  areas: ['red', 'yellow'],
  preparedAt: '2026-12-24T08:00:00Z',
  fingerprint: 'f',
  patients,
  left: [],
});
const line = { id: 'line1', part: 'background' as const, source: 'N1', quote: 'Troponin sent.' };
const entry = (patch: Partial<Entry> = {}): Entry => ({ ...EMPTY, ...patch });

describe('the handover sheet', () => {
  it('says an open point with its time, and an unknown one under its own name', () => {
    expect(toDoText({ kind: 'mlc', at: null, late: false })).toBe(
      'Decide if it is a medico-legal case',
    );
    expect(toDoText({ kind: 'retriage', at: '2026-12-24T04:30:00Z', late: true })).toMatch(
      /^Re-triage, due .*10:00$/,
    );
    expect(toDoText({ kind: 'new_kind', at: null, late: false })).toBe('new kind');
    expect(missingText(['spo2', 'doctor_note', 'x_y'])).toBe("SpO₂, doctor's note, x y");
  });

  it('shows the date only when it is not today', () => {
    const now = Date.parse('2026-12-24T19:00:00Z'); // 25 Dec, 00:30 IST
    expect(shortTime('2026-12-24T18:45:00Z', now)).toBe('00:15');
    expect(shortTime('2026-12-24T18:15:00Z', now)).toContain('24 Dec');
  });

  it('marks a picked sentence where it stands, and keeps every word around it', () => {
    const fact = note('N1', 'Chest pain? No. Troponin  sent. Family informed.');
    const parts = pieces(fact, [{ ...line, kept: true }]);
    expect(parts).toEqual([
      { text: 'Chest pain? No. ', line: null },
      { text: 'Troponin sent.', line: 'kept' },
      { text: ' Family informed.', line: null },
    ]);
    expect(pieces(fact, [{ ...line, source: 'N2', kept: true }])).toHaveLength(1);
  });

  it('offers every sentence unticked, and says how many the check removed', () => {
    const e = withRun(entry({ note: 'mine' }), {
      callId: 'c',
      outcome: 'lines',
      lines: [line],
      removed: ['zone', 'instruction'],
      read: [],
      steps: 2,
    });
    expect(e.lines).toMatchObject([{ kept: false, callId: 'c', field: 'line1' }]);
    expect(e.read).toBe(true);
    expect(e.note).toBe('mine');
    expect(e.said).toBe('2 sentences were not shown: not found in the records, or not allowed.');
  });

  it('sends only what a person ticked or typed, and never a fact', () => {
    const entries = new Map([
      [
        'a',
        entry({
          items: ' Call lab \n\nBed 4 ',
          lines: [
            { ...line, kept: true, edited: ' ' },
            { ...line, id: 'line2', kept: false },
          ],
        }),
      ],
      ['b', entry({ lines: [{ ...line, kept: false }] })],
    ]);
    const body = approval(draft([patient('a'), patient('b')]), entries, ['left-1']);
    expect(body.areas).toBe('red,yellow');
    expect(body.closedLeft).toEqual(['left-1']);
    expect(body.patients).toEqual([
      {
        arrivalId: 'a',
        note: '',
        newItems: ['Call lab', 'Bed 4'],
        closedItems: [],
        lines: [{ part: 'background', source: 'N1', quote: 'Troponin sent.', edited: null }],
      },
    ]);
  });

  it('tells the ledger what the person did with each sentence', () => {
    const lines = [
      { ...line, field: 'line1', kept: true },
      { ...line, field: 'line2', kept: true, edited: 'Troponin sent at 10' },
      { ...line, field: 'line3', kept: false, edited: 'typed, then not ticked' },
    ].map((l) => ({ ...l, callId: 'c' }));
    expect(reviews([entry({ lines }), entry({ note: 'x' })])).toEqual([
      {
        callId: 'c',
        fields: [
          { field: 'line1', decision: 'accepted' },
          { field: 'line2', decision: 'edited' },
          { field: 'line3', decision: 'rejected' },
        ],
      },
    ]);
  });

  it('keeps typed text on a newer sheet, follows a sentence to its record and drops one that is gone', () => {
    const old = draft([
      patient('a', { carried: [{ id: 'i1', text: 'x', openedAt: '2026-12-24T04:00:00Z' }] }),
      patient('b'),
      patient('c'),
    ]);
    const now = draft([
      patient('a', {
        facts: [note('N1', 'Pain less.'), note('N2', 'Chest pain? No. Troponin sent.')],
      }),
      patient('c'),
    ]);
    const entries = new Map([
      [
        'a',
        entry({
          note: 'tell son',
          closed: ['i1'],
          lines: [{ ...line, kept: true }],
        }),
      ],
      ['b', entry({ note: 'waits for X-ray', items: 'Call porter' })],
    ]);
    const next = rebase(old, now, entries);
    expect(next.entries.get('a')).toMatchObject({
      note: 'tell son',
      closed: [],
      lines: [{ source: 'N2', kept: true }],
    });
    expect([...next.changed]).toEqual(['a']);
    expect(next.lost).toEqual([
      'T-b Patient b is not on this sheet now. You had: waits for X-ray; Call porter',
    ]);
  });

  it('never moves a tick to another record, and says what was ticked', () => {
    const cvs = (text: string) => ({ ...note('N1', text), label: "Doctor's note: cvs" });
    const rs = { ...note('N2', 'No abnormality.'), label: "Doctor's note: rs" };
    const ticked = entry({
      read: true,
      lines: [{ ...line, quote: 'No abnormality.', edited: 'Heart fine', kept: true }],
    });
    const next = rebase(
      draft([patient('a', { facts: [cvs('No abnormality.'), rs] })]),
      draft([patient('a', { facts: [cvs('Murmur.'), rs] })]),
      new Map([['a', ticked]]),
    );
    expect(next.entries.get('a')).toMatchObject({ lines: [], read: false });
    expect(next.lost).toEqual([
      'T-a Patient a: the record of this sentence changed. You had: Heart fine',
    ]);
  });

  it('can be asked again after a failure, and a new run keeps what was ticked', () => {
    const run = { callId: 'c2', outcome: 'lines', lines: [line], removed: [], read: [], steps: 2 };
    const failed = withRun(entry(), { ...run, outcome: 'unavailable', lines: [] } as Run);
    expect(failed.read).toBe(false);
    const kept = { ...line, id: 'c1/line1', kept: true };
    expect(withRun(entry({ lines: [kept] }), run as Run).lines).toEqual([kept]);
  });

  it('stops a text that the server would refuse', () => {
    expect(entryProblem(entry({ items: 'a\nb' }))).toBeNull();
    expect(entryProblem(entry({ items: 'x'.repeat(201) }))).toContain('200');
    expect(entryProblem(entry({ items: Array(11).fill('x').join('\n') }))).toContain('10');
    expect(entryProblem(entry({ note: 'x'.repeat(501) }))).toContain('500');
    const long = { ...line, kept: true, edited: 'x'.repeat(401) };
    expect(entryProblem(entry({ lines: [long] }))).toContain('400');
    expect(entryProblem(entry({ lines: [{ ...long, kept: false }] }))).toBeNull();
    expect(entryProblem(entry({ lines: Array(7).fill({ ...line, kept: true }) }))).toContain('6');
  });
});
