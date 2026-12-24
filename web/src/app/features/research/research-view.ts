import type { Schemas } from '../../core/api/api';

export type DataQuery = Schemas['DataQuery'];
export type DataQuality = Schemas['DataQuality'];
export type Answer = Schemas['AnswerDataQuery']['answer'];

/** Each check in words, the thing it asks about, and the question it suggests to the site. */
interface CheckText {
  label: string;
  thing: string;
  question: string;
}

const missing = (label: string, thing: string): CheckText => ({
  label: `${label} missing`,
  thing,
  question: `No ${thing} is saved. What does the paper record say?`,
});
const impossible = (label: string, thing: string, limits: string): CheckText => ({
  label: `${label} outside ${limits}`,
  thing,
  question: `This ${thing} is not possible. What does the paper record say?`,
});

const CHECKS: Readonly<Record<string, CheckText>> = {
  temperature_missing: missing('Temperature', 'temperature'),
  respiratory_rate_missing: missing('Respiratory rate', 'respiratory rate'),
  spo2_missing: missing('SpO₂', 'SpO₂'),
  heart_rate_missing: missing('Heart rate', 'heart rate'),
  systolic_bp_missing: missing('Systolic BP', 'systolic BP'),
  phone_reason_missing: {
    label: 'No phone, no reason',
    thing: 'reason',
    question: 'No phone number and no reason are saved. Why was there no number?',
  },
  override_reason_missing: {
    label: 'Zone lowered, no reason',
    thing: 'reason',
    question: 'The zone was lowered without a reason. What was the reason?',
  },
  arrival_time_missing: {
    label: 'Paper: no arrival time',
    thing: 'arrival time',
    question: 'The paper form has no arrival time. What does the hospital register say?',
  },
  triage_time_missing: {
    label: 'Paper: no triage time',
    thing: 'triage time',
    question: 'The paper form shows a triage but no time. When was the patient examined?',
  },
  paper_entries_differ: {
    label: 'Paper: two entries differ',
    thing: 'paper form',
    question: 'The two entries of this paper form differ. Please settle them from the paper.',
  },
  temperature_impossible: impossible('Temperature', 'temperature', '25–45 °C'),
  respiratory_rate_impossible: impossible('Respiratory rate', 'respiratory rate', '0–100'),
  spo2_impossible: impossible('SpO₂', 'SpO₂', '0–100 %'),
  heart_rate_impossible: impossible('Heart rate', 'heart rate', '0–300'),
  systolic_bp_impossible: impossible('Systolic BP', 'systolic BP', '0–300'),
  triage_before_arrival: {
    label: 'Triage before arrival',
    thing: 'triage time',
    question: 'The triage time is before the arrival. When was the patient triaged?',
  },
  late_entry: {
    label: 'Entered over 60 min late',
    thing: 'triage time',
    question: 'This triage was entered late. Is the triage time right?',
  },
  duplicate_registration: {
    label: 'Registered twice in 30 min',
    thing: 'visit',
    question: 'This person was registered twice within 30 minutes. Is it the same visit?',
  },
};

const UNITS: Readonly<Record<string, string>> = {
  temperature_c: '°C',
  respiratory_rate: '/min',
  spo2: '%',
  heart_rate: '/min',
  systolic_bp: 'mmHg',
};

const CODES: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  phone_reason: {
    no_phone: 'Has no phone',
    unconscious: 'Patient unconscious',
    refused: 'Did not want to give it',
    not_known: 'Number not known',
  },
  override_reason: {
    remeasured_normal: 'Measured again, normal',
    normal_for_patient: 'Normal for this patient',
    wrong_reading: 'Wrong reading',
    doctor_advised: 'Doctor advised it',
  },
};

export const KINDS: Readonly<Record<string, string>> = {
  missing: 'Missing',
  impossible: 'Impossible',
  late: 'Late',
  duplicate: 'Duplicate',
};

export const checkLabel = (code: string): string => CHECKS[code]?.label ?? code;
export const suggestedQuestion = (code: string): string => CHECKS[code]?.question ?? '';

const IST = { timeZone: 'Asia/Kolkata' } as const;
const DAY_TIME = new Intl.DateTimeFormat('en-GB', {
  ...IST,
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
});
const DAY = new Intl.DateTimeFormat('en-GB', { ...IST, day: 'numeric', month: 'short' });

export const dayTime = (iso: string): string => DAY_TIME.format(new Date(iso));
export const weekLabel = (monday: string): string =>
  `Week of ${DAY.format(new Date(`${monday}T12:00:00+05:30`))}`;
/** The day of a query's status. */
export const when = (q: DataQuery): string =>
  q.closedAt
    ? DAY.format(new Date(q.closedAt))
    : q.answeredAt
      ? DAY.format(new Date(q.answeredAt))
      : `Asked ${DAY.format(new Date(q.raisedAt))}`;
/** Enough of a random id to tell two records apart on a screen. */
export const shortId = (id: string): string => id.slice(0, 8);

/** The doubtful value as a person reads it. */
export function doubtful(check: string, field: string, value: string | null): string {
  if (check === 'duplicate_registration') return 'Second registration';
  if (check === 'paper_entries_differ') return 'Not settled';
  if (value === null) return 'Missing';
  if (check === 'late_entry') return `${value} late`;
  if (check === 'triage_before_arrival') return `${value} before arrival`;
  return withUnit(field, value);
}

const withUnit = (field: string, value: string): string =>
  UNITS[field] ? `${value} ${UNITS[field]}` : value;

/** The site's answer in words. */
export function answerText(q: DataQuery): string {
  switch (q.answer) {
    case 'corrected':
      if (q.field in CODES) return CODES[q.field][q.newValue!] ?? q.newValue!;
      if (q.field in UNITS) return withUnit(q.field, q.newValue!);
      return `${q.check === 'arrival_time_missing' ? 'Arrived' : 'Triaged'} ${dayTime(q.newValue!)}`;
    case 'confirmed':
      return confirmLabel(q.check);
    case 'not_available':
      return NOT_RECORDED;
    case 'duplicate':
      return SAME_VISIT;
    default:
      return '';
  }
}

const NOT_RECORDED = 'Not in the paper record';
const SAME_VISIT = 'Same visit, registered twice';
const CONFIRMED: Readonly<Record<string, string>> = {
  duplicate_registration: 'Two separate visits',
  paper_entries_differ: 'Settled now, on the paper forms screen',
};
const confirmLabel = (check: string): string => CONFIRMED[check] ?? 'The triage time is right';

/** What a site may answer to a check. The API accepts the same and nothing else. */
export function answersFor(check: string): { answer: Answer; label: string }[] {
  if (check === 'duplicate_registration')
    return [
      { answer: 'duplicate', label: SAME_VISIT },
      { answer: 'confirmed', label: confirmLabel(check) },
    ];
  if (check === 'paper_entries_differ')
    return [{ answer: 'confirmed', label: confirmLabel(check) }];
  const correct = {
    answer: 'corrected' as const,
    label: `The right ${CHECKS[check]?.thing ?? 'value'} is`,
  };
  const unknown = { answer: 'not_available' as const, label: NOT_RECORDED };
  return check === 'late_entry' || check === 'triage_before_arrival'
    ? [{ answer: 'confirmed', label: confirmLabel(check) }, correct, unknown]
    : [correct, unknown];
}

/** How the right value is given: a number, one of a few codes, or a time. */
export function valueInput(
  field: string,
):
  | { kind: 'number'; unit: string }
  | { kind: 'code'; options: [string, string][] }
  | { kind: 'time' } {
  if (field in CODES) return { kind: 'code', options: Object.entries(CODES[field]) };
  return field in UNITS ? { kind: 'number', unit: UNITS[field] } : { kind: 'time' };
}

/** What the API stores: a time typed at the site is Indian time, whatever clock the computer is on. */
export const toApiValue = (field: string, typed: string): string =>
  valueInput(field).kind === 'time' && typed ? `${typed}:00+05:30` : typed.trim();

export interface Row {
  check: string;
  label: string;
  cells: number[];
  total: number;
}

export interface Matrix {
  sites: { siteId: string; code: string }[];
  visits: number[];
  totalVisits: number;
  groups: { kind: string; label: string; rows: Row[] }[];
  /** The highest share of a site's visits that one check finds. */
  maxShare: number;
}

/** Checks by site for one week, or for all of them. */
export function matrix(q: DataQuality, week: string | null): Matrix {
  const inWeek = (w: { weekStart: string }) => week === null || w.weekStart === week;
  const at = new Map<string, number>();
  const add = (key: string, n: number) => at.set(key, (at.get(key) ?? 0) + n);
  for (const t of q.totals.filter(inWeek)) add(t.siteId, t.visits);
  for (const c of q.counts.filter(inWeek)) add(`${c.check}|${c.siteId}`, c.count);
  const row = (check: string): Row => {
    const cells = q.sites.map((s) => at.get(`${check}|${s.siteId}`) ?? 0);
    return { check, label: checkLabel(check), cells, total: cells.reduce((a, b) => a + b, 0) };
  };
  const visits = q.sites.map((s) => at.get(s.siteId) ?? 0);
  const groups = Object.entries(KINDS).map(([kind, label]) => ({
    kind,
    label,
    rows: q.checks.filter((c) => c.kind === kind).map((c) => row(c.code)),
  }));
  return {
    sites: q.sites,
    visits,
    totalVisits: visits.reduce((a, b) => a + b, 0),
    groups,
    maxShare: Math.max(
      ...groups.flatMap((g) => g.rows.flatMap((r) => r.cells.map((c, i) => c / (visits[i] || 1)))),
    ),
  };
}

/** The last day that was over, in Indian time, when the study data was refreshed; the API takes no later one. */
export function lastFullDay(refreshedAt: string | null): string {
  if (!refreshedAt) return '';
  return new Date(Date.parse(refreshedAt) + (5.5 - 24) * 3_600_000).toISOString().slice(0, 10);
}

const LONG_DAY = new Intl.DateTimeFormat('en-GB', {
  ...IST,
  day: 'numeric',
  month: 'short',
  year: 'numeric',
});
/** When a visit was, as far as it is known: a paper form can have a day and no time. */
export const visitTime = (v: { day: string | null; arrivedAt: string | null }): string =>
  v.arrivedAt ? dayTime(v.arrivedAt) : v.day ? `${longDay(v.day)}, no time` : '';
/** What leads the desk to the paper: the token of an app visit, or the number written on a form. */
export const paperName = (q: { token: string | null; formNo: string | null }): string =>
  q.formNo ? `Form ${q.formNo}` : (q.token ?? '–');
export const longDay = (day: string): string => LONG_DAY.format(new Date(`${day}T12:00:00+05:30`));

export const fileSize = (bytes: number): string =>
  bytes < 1_000_000 ? `${Math.ceil(bytes / 1000)} KB` : `${(bytes / 1_000_000).toFixed(1)} MB`;
