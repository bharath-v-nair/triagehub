import type { Schemas } from '../../core/api/api';
import { label } from '../../core/labels';
import { CHOICES, type Draft, FIELD_LABELS, type Field, NUMBERS, dayText } from './paper-view';

export type PhotoReply = Schemas['PaperPhotoReply'];
type Proposal = PhotoReply['proposals'][number];

/** One thing the photo reader says. The person answers each one (ADR 0051). */
export interface Item {
  id: string;
  /** The name in the AI answer, for the record of what was accepted. */
  field: string;
  label: string;
  text: string;
  box?: string;
  proposal?: Proposal;
}

/** The names of the answer that differ from the names of the form. */
const FORM_FIELD: Readonly<Record<string, Field>> = {
  age: 'ageMonths',
  temperature: 'temperatureC',
};

export const formField = (field: string): Field => FORM_FIELD[field] ?? (field as Field);

const text = (p: Proposal): string => {
  if (p.field === 'day') return dayText(p.value);
  if (p.field === 'temperature') return `${p.value} °${p.unit}`;
  if (p.unit) return `${p.value} ${p.unit}`;
  const choice = CHOICES[p.field as Field]?.find(([value]) => value === p.value)?.[1];
  const unit = NUMBERS.find((n) => n.field === p.field)?.unit;
  return choice ?? (unit ? `${p.value} ${unit}` : p.value);
};

export const itemsOf = (reply: PhotoReply): Item[] => [
  ...reply.proposals.map((proposal) => ({
    id: proposal.field,
    field: proposal.field,
    label: FIELD_LABELS[formField(proposal.field)],
    text: text(proposal),
    proposal,
  })),
  ...reply.boxes.map((box) => ({
    id: box,
    field: 'ticked',
    label: 'Ticked box',
    text: label(box),
    box,
  })),
];

/** What the person has to look up on the paper, in words. */
export const toLookUp = (reply: PhotoReply): string[] => [
  ...reply.unreadable.map((f) => FIELD_LABELS[formField(f)]),
  ...reply.unsureBoxes.map((b) => `Box “${label(b)}”`),
];

/** The draft with one confirmed item. */
export function put(draft: Draft, item: Item): Draft {
  if (item.box) return { ...draft, ticked: new Set([...draft.ticked, item.box]) };
  const { field, value, unit } = item.proposal!;
  switch (field) {
    case 'day':
      return { ...draft, day: value };
    case 'examinedAt':
      return { ...draft, clocks: { ...draft.clocks, examinedAt: { time: value, plus: 0 } } };
    case 'age':
      return { ...draft, age: value, ageUnit: unit === 'months' ? 'months' : 'years' };
    case 'temperature':
      return {
        ...draft,
        fahrenheit: unit === 'F',
        text: { ...draft.text, temperatureC: value },
      };
    default:
      return { ...draft, text: { ...draft.text, [field]: value } };
  }
}

/** For the record of suggestions: the boxes are one field there. */
export function decisions(
  items: readonly Item[],
  answers: ReadonlyMap<string, boolean>,
): { field: string; decision: 'accepted' | 'edited' | 'rejected' }[] {
  return [...new Set(items.map((i) => i.field))].map((field) => {
    const right = items.filter((i) => i.field === field).map((i) => answers.get(i.id));
    return {
      field,
      decision: right.every(Boolean) ? 'accepted' : right.some(Boolean) ? 'edited' : 'rejected',
    };
  });
}

/** The black cover, in hundredths of the picture. */
export interface Cover {
  x: number;
  y: number;
  w: number;
  h: number;
}

/** From one corner to the other, inside the picture. */
export function coverOf(from: { x: number; y: number }, to: { x: number; y: number }): Cover {
  const clamp = (n: number) => Math.min(100, Math.max(0, n));
  const [x1, x2] = [clamp(from.x), clamp(to.x)].sort((a, b) => a - b);
  const [y1, y2] = [clamp(from.y), clamp(to.y)].sort((a, b) => a - b);
  return { x: x1, y: y1, w: x2 - x1, h: y2 - y1 };
}
