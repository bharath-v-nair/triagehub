import type { Schemas } from '../../core/api/api';
import type { OutboxEntry } from '../../core/store/live-db';
import { label } from '../../core/labels';
import { DISPOSITIONS } from '../board/doctor-command';

export type ConflictList = Schemas['SyncConflictList'];
export type Conflict = Schemas['SyncConflictItem'];
export type Side = NonNullable<Conflict['first']>;
export type Outcome = Schemas['ConflictOutcome'];

const ZONE: Record<string, string> = {
  red: 'Red',
  yellow: 'Yellow',
  green: 'Green',
  black: 'Black',
};
export const zoneName = (zone: string | null): string => (zone && ZONE[zone]) || 'no zone';
export const dispositionName = (kind: string | null): string =>
  DISPOSITIONS.find((d) => d.kind === kind)?.label ?? label(kind);

/** What happened and what is true now, for a nurse who has never heard of a "sync conflict". */
export function story(c: Conflict): { title: string; text: string } {
  switch (c.kind) {
    case 'zone_conflict':
      return {
        title: 'Two triages, two zones',
        text: `One was written without a connection, so neither nurse saw the other’s. The board shows ${zoneName(c.heldZone)}, the more urgent one, until someone has seen the patient.`,
      };
    case 'second_disposition':
      return {
        title: 'Two decisions for one patient',
        text: 'The first one that reached the server is on the record. The second one is kept here.',
      };
    case 'stub_merge':
      return {
        title: 'A triage without a patient',
        text: `A tablet triaged slip ${c.token ?? '?'}, but no patient is registered with that slip. The patient is not on the board as triaged.`,
      };
    default:
      return { title: 'Two records disagree', text: 'Ask the coordinator.' };
  }
}

export const CHOICE: Record<Outcome, string> = {
  kept_urgent: 'I have seen the patient, keep the zone',
  first_stands: 'The first decision is right',
  second_right: 'The second decision is right',
  linked: 'Link to a patient',
  no_patient: 'No such patient',
};
export const needsNote = (o: Outcome): boolean => o === 'second_right' || o === 'no_patient';

/** How it ended, in the list of the last 7 days. */
export function ending(c: Conflict): string {
  const ends: Record<string, string> = {
    kept_urgent: `Seen; ${zoneName(c.heldZone)} kept`,
    retriaged: 'Triaged again',
    visit_ended: 'The patient left the ED',
    first_stands: 'First decision stands',
    second_right: 'Second decision is right',
    linked: c.resolvedBy ? 'Linked by hand' : 'Joined by the slip number',
    no_patient: 'No such patient',
  };
  return ends[c.outcome ?? 'linked'] ?? label(c.outcome);
}

const KIND: Record<string, string> = {
  RegisterArrival: 'Registration',
  RecordTriage: 'Triage',
  RecordDisposition: 'Decision',
  RaiseMlc: 'MLC flag',
  RecordLwbs: 'Call or left without being seen',
};
/** "RecordLeftEd" → "Left ed" for a kind that has no name here yet. */
export const workName = (kind: string): string =>
  KIND[kind] ??
  label(
    kind
      .replace(/^Record/, '')
      .replace(/([a-z])([A-Z])/g, '$1_$2')
      .toLowerCase(),
  );

/** What a saved item on this device waits for. */
export function deviceState(e: OutboxEntry): string {
  if (e.status === 'conflict')
    return 'The server has another one already. A person decides under “To decide”.';
  if (e.status === 'rejected') return 'The server did not accept it. It is safe on this device.';
  return e.attempts ? 'Waiting. It is sent again by itself.' : 'Waiting to be sent.';
}
export const ownNote = (e: OutboxEntry): string | null => {
  const note = (e.body as { note?: unknown } | null)?.note;
  return e.status === 'conflict' && typeof note === 'string' && note.trim() ? note : null;
};
