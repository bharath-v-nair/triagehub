import type { Schemas } from '../../core/api/api';

export type RegistrationKind = 'new' | 'unknown' | 'found';
export type Sex = 'male' | 'female' | 'other';
export type SkipReason = 'no_phone' | 'unconscious' | 'refused' | 'not_known';
export type ArrivalMode = Schemas['RegisterArrival']['modeOfArrival'];
export type RegisterArrival = Schemas['RegisterArrival'];
export type PatientSummary = Schemas['PatientSummary'];
export type FieldName = 'name' | 'age' | 'sex' | 'phone' | 'address';

export interface RegistrationForm {
  kind: RegistrationKind;
  /** The search text, kept for the exact lookup that found a masked patient. */
  query: string;
  found: PatientSummary | null;
  name: string;
  age: string;
  sex: Sex | null;
  phone: string;
  phoneSkipReason: SkipReason | null;
  address: string;
  addressSkipReason: SkipReason | null;
  marks: string;
  mode: ArrivalMode;
  broughtByName: string;
  broughtByRelation: string;
  possibleMlc: boolean;
  broughtDead: boolean;
}

export function blankForm(kind: RegistrationKind, query = ''): RegistrationForm {
  return {
    kind,
    query,
    found: null,
    name: '',
    age: '',
    sex: null,
    phone: '',
    phoneSkipReason: null,
    address: '',
    addressSkipReason: null,
    marks: '',
    mode: 'walk_in',
    broughtByName: '',
    broughtByRelation: '',
    possibleMlc: false,
    broughtDead: false,
  };
}

const orNull = (s: string) => (s.trim() === '' ? null : s.trim());

/**
 * The RegisterArrival command for the form (ADR 0017): name, age and sex are required unless unknown; phone and address
 * are asked every time and a blank one needs a skip reason. A found TriageHub patient is linked by id (the server knows
 * whether its record has a phone, so a reason is optional there); an eHealth match without one becomes a new patient
 * carrying its UHID. TriageHub never issues a UHID.
 */
export function buildRegistration(
  f: RegistrationForm,
  ids: { arrivalId: string; patientId: string; arrivedAt: string },
): { errors: FieldName[]; body: RegisterArrival | null } {
  const linked = f.kind === 'found' && f.found?.patientId ? f.found : null;
  const ehealth = f.kind === 'found' && !linked ? f.found : null;
  const name = ehealth?.name ?? f.name;
  const sex = (ehealth?.sex as Sex | undefined) ?? f.sex;
  // An eHealth match may lack the age or phone; the form asks for what it lacks.
  const ageText = ehealth?.ageYears != null ? String(ehealth.ageYears) : f.age;
  const phone = ehealth?.phone || f.phone;
  const age = Number(ageText);

  const errors: FieldName[] = [];
  if (!linked) {
    if (f.kind !== 'unknown' && name.trim() === '') errors.push('name');
    if (ageText.trim() === '' || !Number.isInteger(age) || age < 0 || age > 120) errors.push('age');
    if (!sex) errors.push('sex');
    if (phone.trim() === '' && !f.phoneSkipReason) errors.push('phone');
    if (f.address.trim() === '' && !f.addressSkipReason) errors.push('address');
  }
  if (errors.length > 0) return { errors, body: null };

  const masked = linked?.masked === true;
  const byPhone = /^[0-9+ -]+$/.test(f.query.trim());
  const body: RegisterArrival = {
    arrivalId: ids.arrivalId,
    // Device time of arrival, so an offline registration synced later keeps its real wait (never shorter).
    arrivedAt: ids.arrivedAt,
    patientId: linked?.patientId ?? ids.patientId,
    exactLookup: masked
      ? { uhid: byPhone ? null : f.query.trim(), phone: byPhone ? f.query.trim() : null }
      : null,
    newPatient: linked
      ? null
      : {
          name: f.kind === 'unknown' ? '' : name.trim(),
          sex: sex!,
          ageEstimateYears: age,
          birthDate: null,
          phone: orNull(phone),
          address: orNull(f.address),
          identifyingMarks: f.kind === 'unknown' ? orNull(f.marks) : null,
          uhid: ehealth?.uhid ?? null,
        },
    isUnknown: f.kind === 'unknown',
    unknownLabel: f.kind === 'unknown' ? `Unknown ${sex} ~${age}` : null,
    modeOfArrival: f.mode,
    phoneSkipReason: phone.trim() === '' ? f.phoneSkipReason : null,
    addressSkipReason: f.address.trim() === '' ? f.addressSkipReason : null,
    broughtByName: orNull(f.broughtByName),
    broughtByRelation: orNull(f.broughtByRelation),
    possibleMlc: f.possibleMlc,
    broughtDeadAwaitingDoctor: f.broughtDead,
  };
  return { errors: [], body };
}
