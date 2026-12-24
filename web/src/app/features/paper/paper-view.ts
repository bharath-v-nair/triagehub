import type { Schemas } from '../../core/api/api';
import { label } from '../../core/labels';
import { zoneWord } from '../../ui/zone-chip';

export type PaperValues = Schemas['PaperValues'];
export type PaperStatus = Schemas['PaperFormStatus'];
export type Field = keyof PaperValues;

/** A clock time on the form, and how many days after the day of the visit it was. */
export interface Clock {
  time: string;
  plus: number;
}

/** The form while a person types: text as typed, so that a blank stays a blank. */
export interface Draft {
  day: string;
  age: string;
  ageUnit: 'years' | 'months';
  nameBlank: boolean;
  text: Partial<Record<Field, string>>;
  /** The paper gives the temperature in °F. It is stored in °C. */
  fahrenheit: boolean;
  clocks: Partial<Record<Field, Clock>>;
  ticked: ReadonlySet<string>;
}

export const NUMBERS: readonly { field: Field; label: string; unit: string }[] = [
  { field: 'respiratoryRate', label: 'RR', unit: '/min' },
  { field: 'spo2', label: 'SpO₂', unit: '%' },
  { field: 'heartRate', label: 'PR', unit: '/min' },
  { field: 'systolicBp', label: 'SBP', unit: 'mmHg' },
  { field: 'diastolicBp', label: 'DBP', unit: 'mmHg' },
  { field: 'gcs', label: 'GCS', unit: '' },
  { field: 'singleBreathCount', label: 'SBC', unit: 'breath count' },
  { field: 'temperatureC', label: 'Temp', unit: '°C' },
  { field: 'grbsMgDl', label: 'GRBS', unit: 'mg/dL' },
];

export const CHOICES: Readonly<Partial<Record<Field, readonly (readonly [string, string])[]>>> = {
  sex: [
    ['male', 'M'],
    ['female', 'F'],
    ['other', 'Other'],
  ],
  avpu: [
    ['alert', 'A – alert'],
    ['voice', 'V – voice'],
    ['pain', 'P – pain'],
    ['unresponsive', 'U – unresponsive'],
  ],
  zone: [
    ['red', 'Red'],
    ['yellow', 'Yellow'],
    ['green', 'Green'],
  ],
  modeOfArrival: [
    ['walk_in', 'Walk-in'],
    ['ambulance', 'Ambulance'],
    ['referral', 'Referral'],
    ['police', 'Police'],
    ['other', 'Other'],
  ],
  disposition: [
    ['admitted_ward', 'Admitted to a ward'],
    ['admitted_icu', 'Admitted to ICU'],
    ['discharged', 'Discharged'],
    ['referred_higher_centre', 'Referred to a higher centre'],
    ['lama_dama', 'Left against advice (LAMA / DAMA)'],
    ['absconded', 'Left without telling'],
    ['died_in_ed', 'Died in the ED'],
    ['brought_dead', 'Brought dead'],
    ['sent_to_op_fast_track', 'Sent to OP / fast track'],
  ],
};

const CLOCKS = ['arrivedAt', 'examinedAt', 'firstDoctorAt', 'dispositionAt'] as const;

/** How many days after the date of the form each time may lie, as the server accepts it (ADR 0045). */
const LATEST: Readonly<Partial<Record<Field, number>>> = {
  arrivedAt: 0,
  examinedAt: 1,
  firstDoctorAt: 7,
  dispositionAt: 30,
};

/** The days to choose from for a time, with the one it has now. */
export function daysFor(field: Field, now: number): number[] {
  const days = Array.from({ length: (LATEST[field] ?? 0) + 1 }, (_, i) => i);
  return days.includes(now) ? days : [...days, now].sort((a, b) => a - b);
}

export const FIELD_LABELS: Readonly<Record<Field, string>> = {
  day: 'Date',
  arrivedAt: 'Arrival time',
  examinedAt: 'Time of examination',
  ageMonths: 'Age',
  sex: 'Sex',
  nameBlank: 'No name on the form',
  modeOfArrival: 'How the patient came',
  respiratoryRate: 'RR',
  spo2: 'SpO₂',
  heartRate: 'PR',
  systolicBp: 'SBP',
  diastolicBp: 'DBP',
  avpu: 'AVPU',
  gcs: 'GCS',
  singleBreathCount: 'SBC',
  temperatureC: 'Temperature',
  grbsMgDl: 'GRBS',
  ticked: 'Ticked boxes',
  zone: 'Zone on the form',
  firstDoctorAt: 'Seen by a doctor',
  disposition: 'Outcome',
  dispositionAt: 'Time of the outcome',
};

export const STATUS: Readonly<Record<PaperStatus, string>> = {
  waiting: 'To enter again',
  differs: 'To settle',
  entered: 'Entered once',
  matched: 'Entered twice, same',
  settled: 'Settled',
};

export const REASONS: readonly (readonly [Schemas['PaperSettleReason'], string])[] = [
  ['typing_error', 'Typing error'],
  ['misread', 'Misread'],
  ['unclear_writing', 'Unclear writing'],
  ['left_out', 'Something was left out'],
];

/** Forms come in piles of one day, so the next form starts with the day of the last one. */
export const blank = (day = ''): Draft => ({
  day,
  age: '',
  ageUnit: 'years',
  nameBlank: false,
  text: {},
  fahrenheit: false,
  clocks: {},
  ticked: new Set(),
});

const IST_MS = 5.5 * 60 * 60 * 1000;
const DAY_MS = 24 * 60 * 60 * 1000;

const addDays = (day: string, days: number): string =>
  new Date(Date.parse(`${day}T00:00:00Z`) + days * DAY_MS).toISOString().slice(0, 10);

/** 1045, 10:45 or 10.45 as 10:45, on the 24-hour clock; null when it is no time. */
export function timeOf(typed: string): string | null {
  const [, h, m] = /^(\d{1,2})[:.]?(\d{2})$/.exec(typed.trim()) ?? [];
  return h && +h < 24 && +m < 60 ? `${h.padStart(2, '0')}:${m}` : null;
}

const monthsOf = (draft: Draft): number | null =>
  draft.age.trim()
    ? Number(draft.age.trim().replace(',', '.')) * (draft.ageUnit === 'years' ? 12 : 1)
    : null;

/** What is sent: a blank is left out, never sent as zero. */
export function toValues(draft: Draft): PaperValues {
  const values: Record<string, unknown> = { day: draft.day };
  for (const [field, typed] of Object.entries(draft.text)) {
    const text = typed?.trim();
    if (!text) continue;
    const number = Number(text.replace(',', '.'));
    if (field in CHOICES) values[field] = text;
    else if (field === 'temperatureC' && draft.fahrenheit)
      values[field] = Math.round(((number - 32) * 500) / 9) / 100;
    else values[field] = number;
  }
  const months = monthsOf(draft);
  if (months !== null) values['ageMonths'] = Math.round(months);
  if (draft.nameBlank) values['nameBlank'] = true;
  for (const field of CLOCKS) {
    const clock = draft.clocks[field];
    const time = timeOf(clock?.time ?? '');
    if (clock && time && draft.day)
      values[field] = `${addDays(draft.day, clock.plus)}T${time}:00+05:30`;
  }
  if (draft.ticked.size) values['ticked'] = [...draft.ticked].sort();
  return values as PaperValues;
}

export function toDraft(values: PaperValues): Draft {
  const draft = blank(values.day);
  const text: Partial<Record<Field, string>> = {};
  for (const field of [...NUMBERS.map((n) => n.field), ...(Object.keys(CHOICES) as Field[])]) {
    const value = values[field];
    if (value !== null && value !== undefined) text[field] = String(value);
  }
  const clocks: Partial<Record<Field, Clock>> = {};
  for (const field of CLOCKS) {
    const at = values[field];
    if (!at) continue;
    const local = new Date(Date.parse(at) + IST_MS).toISOString();
    const plus = (Date.parse(local.slice(0, 10)) - Date.parse(values.day)) / DAY_MS;
    clocks[field] = { time: local.slice(11, 16), plus };
  }
  const months = values.ageMonths;
  const years = typeof months === 'number' && months >= 24 && months % 12 === 0;
  return {
    ...draft,
    age: typeof months === 'number' ? String(years ? months / 12 : months) : '',
    ageUnit: typeof months === 'number' && !years ? 'months' : 'years',
    nameBlank: !!values.nameBlank,
    text,
    clocks,
    ticked: new Set(values.ticked ?? []),
  };
}

/**
 * What a settled form sends: the fields that differed as answered now, and every other field exactly as both people read it.
 * A time that did not differ keeps its moment, also when the date of the form is corrected.
 */
export function settled(base: PaperValues, draft: Draft, open: readonly string[]): PaperValues {
  const typed = toValues(draft) as Record<string, unknown>;
  return {
    ...base,
    ...Object.fromEntries(open.map((f) => [f, typed[f] ?? null])),
  } as PaperValues;
}

/** One field of the draft as a text that can be compared; empty when nothing is written. */
export function written(draft: Draft, field: string): string {
  switch (field) {
    case 'day':
      return draft.day;
    case 'ageMonths':
      return draft.age.trim() && `${draft.age.trim()} ${draft.ageUnit}`;
    case 'nameBlank':
      return draft.nameBlank ? 'yes' : '';
    case 'ticked':
      return [...draft.ticked].sort().join();
    default: {
      const clock = draft.clocks[field as Field];
      if (clock?.time.trim()) return `${timeOf(clock.time) ?? clock.time} ${clock.plus}`;
      const text = (draft.text[field as Field] ?? '').trim();
      return text && field === 'temperatureC' && draft.fahrenheit ? `${text} F` : text;
    }
  }
}

/** What stops the form from being sent, and where; null when nothing does. A strange value on the paper is no reason to stop. */
export function problemOf(
  draft: Draft,
  period: { from: string; to: string } | null = null,
): { field: Field; text: string } | null {
  if (!draft.day) return { field: 'day', text: 'Type the date of the form.' };
  if (period && (draft.day < period.from || draft.day > period.to))
    return {
      field: 'day',
      text: `Date: the paper period is ${dayText(period.from)} to ${dayText(period.to)}.`,
    };
  const age = draft.age.trim();
  const months = monthsOf(draft);
  if (
    months !== null &&
    (!/^\d{1,4}([.,]\d{1,2})?$/.test(age) || Math.abs(months - Math.round(months)) > 1e-6)
  )
    return { field: 'ageMonths', text: 'Age: type whole years, or choose months.' };
  for (const { field, label: name } of NUMBERS) {
    const text = (draft.text[field] ?? '').trim();
    if (!text) continue;
    if (field === 'temperatureC') {
      if (!/^\d{1,3}([.,]\d{1,2})?$/.test(text))
        return { field, text: `${name}: type a number like 38.5.` };
      // 98.6 as °C, or 37 as °F: the unit is on the paper, so the person chooses it. Nothing is guessed.
      const value = Number(text.replace(',', '.'));
      if (draft.fahrenheit ? value < 60 : value > 60)
        return {
          field,
          text: `${name}: ${text} is not a temperature in ${draft.fahrenheit ? '°F' : '°C'}. Check the unit.`,
        };
    } else if (!/^\d{1,3}$/.test(text))
      return { field, text: `${name}: type a whole number of up to 3 digits.` };
  }
  for (const field of CLOCKS) {
    const time = draft.clocks[field]?.time.trim();
    if (time && !timeOf(time))
      return { field, text: `${FIELD_LABELS[field]}: type the time as 14:05 (24 hours).` };
  }
  return null;
}

const DAY = new Intl.DateTimeFormat('en-GB', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'UTC',
});
export const dayText = (day: string): string =>
  day ? DAY.format(new Date(`${day}T00:00:00Z`)) : 'Blank';

/** One reading of a field, for a person who compares two. Of the boxes, only those that the `other` entry does not have. */
export function reading(field: string, values: PaperValues, other?: PaperValues): string {
  if (field === 'ticked' && other) {
    const only = (values.ticked ?? []).filter((t) => !other.ticked?.includes(t));
    const same = (values.ticked ?? []).length - only.length;
    return `${only.length ? `Only here: ${only.map((v) => label(v)).join(', ')}` : 'Nothing more'}. Same in both: ${same}.`;
  }
  const value = values[field as Field];
  if (value === null || value === undefined) return field === 'nameBlank' ? 'No' : 'Blank';
  if (field === 'day') return dayText(String(value));
  if (field === 'zone') return zoneWord(String(value));
  if (field === 'nameBlank') return 'Yes';
  if (field === 'ageMonths') {
    const { age, ageUnit } = toDraft(values);
    return `${age} ${ageUnit}`;
  }
  if (Array.isArray(value)) return value.map((v) => label(v)).join(', ');
  const clock = toDraft(values).clocks[field as Field];
  if (clock) return clock.plus ? `${clock.time}, ${plusText(clock.plus)}` : clock.time;
  const choice = CHOICES[field as Field]?.find(([code]) => code === value);
  return choice
    ? choice[1]
    : `${value} ${NUMBERS.find((n) => n.field === field)?.unit ?? ''}`.trim();
}

export const plusText = (days: number): string =>
  days === 0
    ? 'same day'
    : days === 1
      ? 'next day'
      : days < 0
        ? 'day before'
        : `${days} days later`;

/** The boxes whose words begin with, or else hold, what was typed. */
export function findItems(items: readonly string[], typed: string): string[] {
  const words = typed.trim().toLowerCase().split(/\s+/).filter(Boolean);
  if (!words.length) return [];
  const hits = items.filter((i) => words.every((w) => label(i).toLowerCase().includes(w)));
  // Enter ticks the first one, so the box that says exactly what was typed comes first, then those that start with it.
  const whole = words.join(' ');
  const rank = (i: string) => {
    const text = label(i).toLowerCase();
    return text === whole ? 0 : text.startsWith(whole) ? 1 : text.startsWith(words[0]) ? 2 : 3;
  };
  return hits.sort((a, b) => rank(a) - rank(b));
}

/** The draft with one field as another entry has it. */
export function take(draft: Draft, field: string, from: PaperValues): Draft {
  const other = toDraft(from);
  switch (field) {
    case 'day':
      return { ...draft, day: other.day };
    case 'ageMonths':
      return { ...draft, age: other.age, ageUnit: other.ageUnit };
    case 'nameBlank':
      return { ...draft, nameBlank: other.nameBlank };
    case 'ticked':
      return { ...draft, ticked: other.ticked };
    default: {
      const f = field as Field;
      return {
        ...draft,
        text: { ...draft.text, [f]: other.text[f] },
        fahrenheit: f !== 'temperatureC' && draft.fahrenheit,
        clocks: { ...draft.clocks, [f]: other.clocks[f] },
      };
    }
  }
}
