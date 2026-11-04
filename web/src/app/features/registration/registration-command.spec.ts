import {
  type RegistrationForm,
  blankForm,
  buildRegistration,
  noSignsOfLifeForm,
} from './registration-command';

const ids = {
  arrivalId: crypto.randomUUID(),
  patientId: crypto.randomUUID(),
  arrivedAt: '2026-10-29T10:42:00.000Z',
};
const form = (over: Partial<RegistrationForm>): RegistrationForm => ({
  ...blankForm('new'),
  ...over,
});

describe('buildRegistration (ADR 0017 identity rules)', () => {
  it('needs name, age and sex for a new patient', () => {
    const r = buildRegistration(form({}), ids);
    expect(r.errors).toEqual(expect.arrayContaining(['name', 'age', 'sex', 'phone', 'address']));
    expect(r.body).toBeNull();
  });

  it('accepts a blank phone or address only with a skip reason', () => {
    const base = form({ name: 'Synthetic A', age: '30', sex: 'female' });
    expect(buildRegistration(base, ids).errors).toEqual(['phone', 'address']);
    const ok = buildRegistration(
      { ...base, phoneSkipReason: 'no_phone', address: 'Synthetic Lane' },
      ids,
    );
    expect(ok.errors).toEqual([]);
    expect(ok.body).toMatchObject({
      arrivalId: ids.arrivalId,
      patientId: ids.patientId,
      arrivedAt: ids.arrivedAt,
      phoneSkipReason: 'no_phone',
      addressSkipReason: null,
      isUnknown: false,
      newPatient: {
        name: 'Synthetic A',
        sex: 'female',
        ageEstimateYears: 30,
        phone: null,
        address: 'Synthetic Lane',
        uhid: null,
      },
    });
  });

  it('rejects an age outside 0-120', () => {
    const r = buildRegistration(
      form({ name: 'X', age: '130', sex: 'male', phone: '9', address: 'a' }),
      ids,
    );
    expect(r.errors).toEqual(['age']);
  });

  it('labels an unknown patient by sex and estimated age, with no name', () => {
    const r = buildRegistration(
      {
        ...blankForm('unknown'),
        sex: 'male',
        age: '40',
        marks: 'Blue shirt',
        phoneSkipReason: 'unconscious',
        addressSkipReason: 'unconscious',
      },
      ids,
    );
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      isUnknown: true,
      unknownLabel: 'Unknown male ~40',
      newPatient: { name: '', sex: 'male', ageEstimateYears: 40, identifyingMarks: 'Blue shirt' },
    });
  });

  it('links a found local patient by id and sends no new patient', () => {
    const patientId = crypto.randomUUID();
    const r = buildRegistration(
      {
        ...blankForm('found'),
        found: { patientId, name: 'Synthetic M', sex: 'female', source: 'local' },
      },
      ids,
    );
    expect(r.errors).toEqual([]);
    expect(r.body?.patientId).toBe(patientId);
    expect(r.body?.newPatient).toBeNull();
    expect(r.body?.exactLookup).toBeNull();
  });

  it('sends the exact lookup that found a masked patient of another site (ADR 0015 B9)', () => {
    const patientId = crypto.randomUUID();
    const r = buildRegistration(
      {
        ...blankForm('found', '9000000002'),
        found: { patientId, name: 'S. M.', sex: 'female', source: 'local', masked: true },
      },
      ids,
    );
    expect(r.body?.exactLookup).toEqual({ uhid: null, phone: '9000000002' });
  });

  it('turns an eHealth match with no TriageHub patient into a new patient with its UHID', () => {
    const r = buildRegistration(
      {
        ...blankForm('found'),
        found: {
          patientId: null,
          uhid: 'SYN-1',
          name: 'Synthetic E',
          sex: 'male',
          ageYears: 61,
          phone: '9000000003',
          source: 'ehealth',
        },
        address: 'Synthetic Lane',
      },
      ids,
    );
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      patientId: ids.patientId,
      newPatient: {
        name: 'Synthetic E',
        sex: 'male',
        ageEstimateYears: 61,
        phone: '9000000003',
        uhid: 'SYN-1',
      },
    });
  });

  it('carries brought-by, possible MLC and brought dead for any patient', () => {
    const r = buildRegistration(
      form({
        name: 'X',
        age: '5',
        sex: 'other',
        phone: '9',
        address: 'a',
        broughtByName: 'Synthetic B',
        broughtByRelation: 'Father',
        possibleMlc: true,
        broughtDead: true,
        mode: 'police',
      }),
      ids,
    );
    expect(r.body).toMatchObject({
      broughtByName: 'Synthetic B',
      broughtByRelation: 'Father',
      possibleMlc: true,
      broughtDeadAwaitingDoctor: true,
      modeOfArrival: 'police',
    });
  });

  it('asks for the age and sex an eHealth match does not carry', () => {
    const found = {
      patientId: null,
      uhid: 'SYN-2',
      name: 'Synthetic F',
      sex: 'female' as const,
      ageYears: null,
      source: 'ehealth' as const,
    };
    const missing = buildRegistration(
      { ...blankForm('found'), found, phoneSkipReason: 'not_known', address: 'a' },
      ids,
    );
    expect(missing.errors).toEqual(['age']);
    const typed = buildRegistration(
      { ...blankForm('found'), found, age: '44', phone: '9000000004', address: 'a' },
      ids,
    );
    expect(typed.body?.newPatient).toMatchObject({ ageEstimateYears: 44, phone: '9000000004' });
  });
});

describe('unknown sex "Not sure" (audit 4 Nov, S2)', () => {
  const unknown = (over: Partial<RegistrationForm>): RegistrationForm => ({
    ...blankForm('unknown'),
    age: '40',
    phoneSkipReason: 'unconscious',
    addressSkipReason: 'unconscious',
    ...over,
  });

  it('sends sex other, so the pregnancy question is still asked, and leaves sex out of the label', () => {
    const r = buildRegistration(unknown({ sex: 'not_sure' }), ids);
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      isUnknown: true,
      unknownLabel: 'Unknown ~40',
      newPatient: { sex: 'other', ageEstimateYears: 40 },
    });
  });

  it('still needs a sex choice: "Not sure" is an answer, a blank is not', () => {
    expect(buildRegistration(unknown({}), ids).errors).toEqual(['sex']);
  });
});

describe('noSignsOfLifeForm (F4, ADR 0015 B10, ADR 0019 §12)', () => {
  it('registers an unnamed arrival as unknown, awaiting the doctor, phone and address not known', () => {
    const f = noSignsOfLifeForm({ name: ' ', age: '25', sex: 'male', mode: 'police' });
    const r = buildRegistration(f, ids);
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      isUnknown: true,
      unknownLabel: 'Unknown male ~25',
      broughtDeadAwaitingDoctor: true,
      modeOfArrival: 'police',
      phoneSkipReason: 'not_known',
      addressSkipReason: 'not_known',
      newPatient: { name: '', sex: 'male', ageEstimateYears: 25 },
    });
  });

  it('keeps a known name as a named new patient', () => {
    const f = noSignsOfLifeForm({
      name: 'Synthetic Ravi',
      age: '70',
      sex: 'not_sure',
      mode: 'ambulance',
    });
    expect(buildRegistration(f, ids).body).toMatchObject({
      isUnknown: false,
      broughtDeadAwaitingDoctor: true,
      newPatient: { name: 'Synthetic Ravi', sex: 'other', ageEstimateYears: 70 },
    });
  });

  it('never registers without the age and sex the doctor and the rules need', () => {
    const f = noSignsOfLifeForm({ name: '', age: '', sex: null, mode: 'walk_in' });
    const r = buildRegistration(f, ids);
    expect(r.errors).toEqual(['age', 'sex']);
    expect(r.body).toBeNull();
  });
});
