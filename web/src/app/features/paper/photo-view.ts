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

/** The draft without that item. What the person has typed over it stays. */
export function take(draft: Draft, item: Item): Draft {
  if (item.box)
    return { ...draft, ticked: new Set([...draft.ticked].filter((b) => b !== item.box)) };
  if (!holds(draft, item)) return draft;
  switch (item.field) {
    case 'day':
      return { ...draft, day: '' };
    case 'examinedAt':
      return { ...draft, clocks: { ...draft.clocks, examinedAt: { time: '', plus: 0 } } };
    case 'age':
      return { ...draft, age: '' };
    default:
      return { ...draft, text: { ...draft.text, [formField(item.field)]: '' } };
  }
}

/** What the person has typed in the field of an item, when it says something else. A box is only added, so it has none. */
export function typedOver(draft: Draft, item: Item): string {
  if (item.box || holds(draft, item)) return '';
  switch (item.field) {
    case 'day':
      return draft.day;
    case 'examinedAt':
      return draft.clocks['examinedAt']?.time ?? '';
    case 'age':
      return draft.age && `${draft.age} ${draft.ageUnit}`;
    default:
      return draft.text[formField(item.field) as keyof Draft['text']] ?? '';
  }
}

/** Whether the form still says what the photo reader said. */
export function holds(draft: Draft, item: Item): boolean {
  const { field, value, unit } = item.proposal ?? { field: '', value: '', unit: null };
  if (item.box) return draft.ticked.has(item.box);
  if (field === 'day') return draft.day === value;
  if (field === 'examinedAt') return draft.clocks['examinedAt']?.time === value;
  if (field === 'age') return draft.age === value && draft.ageUnit === (unit ?? 'years');
  if (field === 'temperature')
    return draft.text.temperatureC === value && draft.fahrenheit === (unit === 'F');
  return draft.text[field as keyof Draft['text']] === value;
}

/** For the record of suggestions: the boxes are one field there. */
export function decisions(
  items: readonly Item[],
  answers: ReadonlyMap<string, boolean>,
  draft: Draft,
): { field: string; decision: 'accepted' | 'edited' | 'rejected' }[] {
  return [...new Set(items.map((i) => i.field))].map((field) => {
    const these = items.filter((i) => i.field === field);
    const right = these.filter((i) => answers.get(i.id));
    // Confirmed and then typed over is not accepted.
    const kept = right.filter((i) => holds(draft, i));
    return {
      field,
      decision: kept.length === these.length ? 'accepted' : right.length ? 'edited' : 'rejected',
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
