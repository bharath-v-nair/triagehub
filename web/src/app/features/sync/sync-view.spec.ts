import type { OutboxEntry } from '../../core/store/live-db';
import { type Conflict, deviceState, ending, ownNote, story, workName } from './sync-view';

const conflict = (o: Partial<Conflict>): Conflict => ({
  id: 'c',
  kind: 'zone_conflict',
  arrivalId: 'a',
  token: '0307',
  patient: 'Ravi K',
  createdAt: '2026-12-10T05:00:00Z',
  heldZone: 'red',
  first: null,
  second: null,
  third: null,
  choices: [],
  outcome: null,
  note: null,
  resolvedAt: null,
  resolvedBy: null,
  ...o,
});
const entry = (o: Partial<OutboxEntry>) =>
  ({ kind: 'RecordTriage', status: 'pending', attempts: 0, body: {}, ...o }) as OutboxEntry;

describe('sync view', () => {
  it('says which zone the board shows while two triages disagree', () =>
    expect(story(conflict({})).text).toContain('The board shows Red, the more urgent one'));

  it('names the slip of a triage without a patient', () =>
    expect(story(conflict({ kind: 'stub_merge', patient: null })).text).toContain('slip 0307'));

  it.each([
    [{ outcome: 'kept_urgent', resolvedBy: 'Asha' }, 'Seen; Red kept'],
    [{ outcome: 'linked' }, 'Joined by the slip number'],
    [{ outcome: 'linked', resolvedBy: 'Asha' }, 'Linked by hand'],
    [{ outcome: null }, 'Joined by the slip number'], // resolved before outcomes were stored
  ])('%j ended as "%s"', (o, text) => expect(ending(conflict(o))).toBe(text));

  it('names work, also a kind it does not know', () => {
    expect(workName('RecordTriage')).toBe('Triage');
    expect(workName('RecordDoctorContact')).toBe('Doctor contact');
  });

  it('shows the note only where the server does not have it', () => {
    expect(ownNote(entry({ status: 'conflict', body: { note: 'Sent home' } }))).toBe('Sent home');
    expect(ownNote(entry({ body: { note: 'Sent home' } }))).toBeNull();
    expect(deviceState(entry({ status: 'rejected' }))).toContain('safe on this device');
  });
});
