import type { Schemas } from '../../core/api/api';
import type { SpeechProblem } from '../../core/speech/speech';
import type { TriageForm } from './triage-command';

export type VoiceReply = Schemas['VoiceReply'];
export type VoiceSign = Schemas['VoiceSign'];
export type VoiceValue = VoiceReply['values'][number];
export type VoiceProblem = VoiceReply['refused'][number]['problem'];

/** The signs in the order of the form, with the names on its tiles. */
const SIGNS: Record<VoiceSign, { name: string; unit: string }> = {
  respiratoryRate: { name: 'Resp. rate', unit: '/min' },
  spo2: { name: 'SpO₂', unit: '%' },
  heartRate: { name: 'Pulse', unit: '/min' },
  systolicBp: { name: 'Systolic BP', unit: 'mmHg' },
  diastolicBp: { name: 'Diastolic BP', unit: 'mmHg' },
  avpu: { name: 'AVPU', unit: '' },
  grbsMgDl: { name: 'GRBS', unit: 'mg/dL' },
  temperature: { name: 'Temperature', unit: '' },
  painScore: { name: 'Pain score', unit: 'of 10' },
};
const ORDER = Object.keys(SIGNS) as VoiceSign[];
const inOrder = (a: { sign: VoiceSign }, b: { sign: VoiceSign }) =>
  ORDER.indexOf(a.sign) - ORDER.indexOf(b.sign);

/** Why a sign was left empty. Each sentence stands behind the name of the sign. */
export const LEFT_EMPTY: Record<VoiceProblem, string> = {
  not_proposed: 'heard, but not understood. Type it in the form.',
  not_in_transcript: 'the value was not in the words.',
  other_number: 'two readings of the words gave different numbers.',
  other_sign: 'the number belongs to another reading.',
  sign_not_named: 'no number was said clearly for this reading.',
  other_person: 'the words may be about another person.',
  said_twice: 'said more than once, with different numbers or words.',
  taken_back: 'you corrected it, but the new number was not clear.',
  not_sure: 'some words near the number were not clear.',
  unreadable: 'the number could not be read.',
  out_of_range: 'the number is outside the range of this reading.',
  wrong_unit: 'the unit does not fit this reading.',
  talks_to_program: 'the text gives orders to the program, so nothing in it is used.',
};

export const MICROPHONE: Record<SpeechProblem, string> = {
  blocked:
    'The browser blocks the microphone. Type the sentence here, or the readings in the form.',
  no_microphone: 'No microphone was found. Type the sentence here, or the readings in the form.',
  no_service:
    'The speech service did not answer. Type the sentence here, or the readings in the form.',
  language: 'This browser cannot hear this language. Try the other one, or type.',
  cut_off: 'The last words were not finished. Check the words, then tap “Find the readings”.',
  failed: 'The microphone stopped. Check the words below, or type.',
};

export interface VoiceRow extends VoiceValue {
  name: string;
  /** "150 mmHg", "100.8 °F", "Voice". */
  shown: string;
  /** What the form holds now ("92", "No pulse felt"); empty when the field is empty. */
  current: string;
  /** The form already holds this value: there is nothing to decide. */
  same: boolean;
}

const word = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** The value of the form for a sign, in words. A finding such as "No pulse felt" is a value too. */
export function inForm(f: TriageForm, sign: VoiceSign): string {
  if (sign === 'heartRate' && f.noPulse) return 'No pulse felt';
  if (sign === 'temperature') {
    if (f.temperatureNotMeasured) return 'Could not measure';
    return f.temperature.trim() && `${f.temperature.trim()} °${f.temperatureUnit}`;
  }
  if (sign === 'avpu') return f.avpu ? word(f.avpu) : '';
  return f[sign].trim();
}

export function row(v: VoiceValue, f: TriageForm): VoiceRow {
  const { name, unit } = SIGNS[v.sign];
  const bare =
    v.sign === 'temperature'
      ? `${v.value} °${v.unit ?? f.temperatureUnit}`
      : v.sign === 'avpu'
        ? word(v.value)
        : v.value;
  const current = inForm(f, v.sign);
  return { ...v, name, shown: unit ? `${bare} ${unit}` : bare, current, same: current === bare };
}

export const rows = (reply: VoiceReply | null, f: TriageForm): VoiceRow[] =>
  [...(reply?.values ?? [])].sort(inOrder).map((v) => row(v, f));

export const leftEmpty = (reply: VoiceReply | null) =>
  [...(reply?.refused ?? [])]
    .sort(inOrder)
    .map((r) => ({ sign: r.sign, name: SIGNS[r.sign].name, why: LEFT_EMPTY[r.problem] }));

/** The fields of the form that a value of this sign touches, as they are now. */
export function fieldsOf(f: TriageForm, sign: VoiceSign): Partial<TriageForm> {
  if (sign === 'heartRate') return { heartRate: f.heartRate, noPulse: f.noPulse };
  if (sign === 'temperature') {
    const { temperature, temperatureUnit, temperatureNotMeasured } = f;
    return { temperature, temperatureUnit, temperatureNotMeasured };
  }
  return { [sign]: f[sign] };
}

/** Puts one confirmed value into the form. It takes the place of "No pulse felt" or "Could not measure". */
export function useValue(f: TriageForm, v: VoiceValue): TriageForm {
  switch (v.sign) {
    case 'heartRate':
      return { ...f, heartRate: v.value, noPulse: false };
    case 'temperature':
      return {
        ...f,
        temperature: v.value,
        temperatureUnit: v.unit ?? f.temperatureUnit,
        temperatureNotMeasured: false,
      };
    case 'avpu':
      return { ...f, avpu: v.value as TriageForm['avpu'] };
    default:
      return { ...f, [v.sign]: v.value };
  }
}

/** What the nurse reads when no value came back. */
export function emptyText(reply: VoiceReply): string {
  if (reply.outcome === 'off')
    return 'Voice entry is switched off here. Type the readings in the form.';
  if (reply.outcome === 'unavailable' && reply.refused.length === 0)
    return reply.readBy === 'rules_fallback'
      ? 'Voice entry found no reading, and the AI did not answer. Type the readings in the form.'
      : 'Voice entry did not answer. Type the readings in the form, or try again.';
  return reply.refused.length > 0
    ? 'No value was clear enough. Say it again, or type the readings in the form.'
    : 'No reading was found in the words. Say the name and the number, for example “pulse 98”.';
}

export const NO_AI =
  'The AI did not answer. Fixed rules read the words, so one check is missing. Compare each value with the monitor.';
