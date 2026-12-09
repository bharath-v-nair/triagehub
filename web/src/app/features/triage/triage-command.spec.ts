import ruleSet from '../../../../../rules/v2/rule-set.json';
import type { Evaluation } from './rule-evaluator';
import {
  type TriageForm,
  blankTriage,
  buildInputs,
  buildTriage,
  complaintGroups,
  confirmedZone,
  isLowering,
  isUndecided,
  listHeading,
  pregnancyAsked,
  sectionsMissing,
} from './triage-command';

const ids = { ruleVersionId: crypto.randomUUID(), performedAt: '2026-10-29T10:00:00.000Z' };
const form = (over: Partial<TriageForm> = {}): TriageForm => ({
  ...blankTriage(),
  age: '30',
  sex: 'male',
  temperature: '98.6',
  temperatureUnit: 'F',
  ...over,
});
const result = (suggestion: Evaluation['suggestion'], firedRules: string[] = []): Evaluation => ({
  suggestion,
  firedRules,
  screenItems: [],
  alerts: [],
  missingInputs: [],
  invalidInputs: [],
});

describe('buildInputs (G.O. form → rule inputs)', () => {
  it('starts blank: a new triage never carries values in', () => {
    const inputs = buildInputs(blankTriage());
    expect(inputs).toMatchObject({
      respiratoryRate: null,
      spo2: null,
      heartRate: null,
      ageMonths: null,
      sex: null,
    });
    expect(inputs['complaints']).toEqual([]);
  });

  it('turns the age into months (years or, for an infant, months)', () => {
    expect(buildInputs(form({ age: '2', ageUnit: 'years' }))['ageMonths']).toBe(24);
    expect(buildInputs(form({ age: '7', ageUnit: 'months' }))['ageMonths']).toBe(7);
    expect(buildInputs(form({ age: 'x' }))['ageMonths']).toBeNull();
    expect(buildInputs(form({ spo2: '0x10' }))['spo2']).toBeNull();
    expect(buildInputs(form({ spo2: '1e2' }))['spo2']).toBeNull();
  });

  describe('"No pulse" (rule version 2, ADR 0019 §12)', () => {
    it('sends an explicit finding and no pulse reading, whatever was typed', () => {
      expect(buildInputs(form({ noPulse: true, heartRate: '80' }))).toMatchObject({
        noPulse: true,
        heartRate: null,
      });
    });
    it('leaves a blank pulse as missing, never as "no pulse" (H24)', () => {
      expect(buildInputs(form({ heartRate: '' }))).toMatchObject({
        noPulse: false,
        heartRate: null,
      });
      expect(buildInputs(form({ heartRate: '72' }))).toMatchObject({
        noPulse: false,
        heartRate: 72,
      });
    });
  });

  describe('cervical spine answer (rule version 2)', () => {
    it('starts unanswered: no default "No"', () => {
      expect(blankTriage().cervicalSpine).toBeNull();
      expect(buildInputs(blankTriage())).toMatchObject({
        cervicalSpine: null,
        cervicalSpineInjury: null,
      });
    });
    it.each([
      ['no', 'no', false],
      ['suspected', 'suspected', true],
      ['not_assessed', 'not_assessed', null],
    ] as const)('sends %s, and the v1 tick box as v1 read it', (answer, sent, v1) => {
      expect(buildInputs(form({ cervicalSpine: answer }))).toMatchObject({
        cervicalSpine: sent,
        cervicalSpineInjury: v1,
      });
    });
    it('sends the single breath count only with a suspected injury', () => {
      expect(
        buildInputs(form({ cervicalSpine: 'suspected', singleBreathCount: '12' }))[
          'singleBreathCount'
        ],
      ).toBe(12);
      expect(
        buildInputs(form({ cervicalSpine: 'no', singleBreathCount: '12' }))['singleBreathCount'],
      ).toBeNull();
      expect(
        buildInputs(form({ cervicalSpine: 'not_assessed', singleBreathCount: '12' }))[
          'singleBreathCount'
        ],
      ).toBeNull();
    });
  });

  it('stores the temperature in °C to 2 decimals with the unit it was entered in (ADR 0019 §9)', () => {
    expect(buildInputs(form({ temperature: '99.3', temperatureUnit: 'F' }))).toMatchObject({
      temperatureC: 37.39,
      temperatureUnit: 'F',
    });
    expect(buildInputs(form({ temperature: '37.5', temperatureUnit: 'C' }))).toMatchObject({
      temperatureC: 37.5,
      temperatureUnit: 'C',
    });
    // A reading that needs a second look is not a reading yet: missing, never a guess.
    expect(buildInputs(form({ temperature: '37.4', temperatureUnit: 'F' }))['temperatureC']).toBe(
      null,
    );
  });

  it('maps the airway observation as on the form: stridor, or patent', () => {
    expect(buildInputs(form({ airway: 'stridor' }))).toMatchObject({ stridor: true, airway: null });
    expect(buildInputs(form({ airway: 'patent' }))).toMatchObject({
      stridor: false,
      airway: 'patent',
    });
  });

  it('asks pregnancy for women and other / unknown sex aged 12–50, and when the age is not known', () => {
    expect(pregnancyAsked(form({ sex: 'female', age: '25' }))).toBe(true);
    expect(pregnancyAsked(form({ sex: 'other', age: '13' }))).toBe(true);
    expect(pregnancyAsked(form({ sex: 'female', age: '' }))).toBe(true);
    expect(pregnancyAsked(form({ sex: 'female', age: '60' }))).toBe(false);
    expect(pregnancyAsked(form({ sex: 'male', age: '25' }))).toBe(false);
    expect(buildInputs(form({ sex: 'male' }))['pregnancy']).toBe('not_applicable');
    expect(buildInputs(form({ sex: 'female', age: '25' }))['pregnancy']).toBeNull();
  });
});

describe('confirmedZone', () => {
  it('is the suggestion unless the nurse chose another; nothing for an incomplete suggestion', () => {
    expect(confirmedZone(result('yellow'), null)).toBe('yellow');
    expect(confirmedZone(result('yellow'), 'red')).toBe('red');
    expect(confirmedZone(result('incomplete'), null)).toBeNull();
  });
});

describe('buildTriage (RecordTriage command)', () => {
  it('records the suggestion, the fired rules and the confirmed zone', () => {
    const r = buildTriage(
      form(),
      result('red', ['spo2_less_than_90_percent']),
      { zone: null, reasonCode: null },
      ids,
    );
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      ruleVersionId: ids.ruleVersionId,
      performedAt: ids.performedAt,
      suggestedZone: 'red',
      firedRules: ['spo2_less_than_90_percent'],
      confirmedZone: 'red',
      overrideReasonCode: null,
    });
  });

  it('needs a zone when the suggestion is incomplete', () => {
    expect(
      buildTriage(form(), result('incomplete'), { zone: null, reasonCode: null }, ids).errors,
    ).toEqual(['zone']);
  });

  it('counts incomplete as Yellow: Red or Yellow is raising and needs no reason (ADR 0023)', () => {
    for (const zone of ['red', 'yellow'] as const) {
      const r = buildTriage(form(), result('incomplete'), { zone, reasonCode: null }, ids);
      expect(r.errors).toEqual([]);
      expect(r.body).toMatchObject({
        suggestedZone: 'incomplete',
        confirmedZone: zone,
        overrideReasonCode: null,
      });
    }
  });

  it('counts incomplete as Yellow: Green is lowering and needs a reason', () => {
    expect(
      buildTriage(form(), result('incomplete'), { zone: 'green', reasonCode: null }, ids).errors,
    ).toEqual(['reason']);
  });

  it('raising needs no reason and sends none', () => {
    const r = buildTriage(
      form(),
      result('green'),
      { zone: 'red', reasonCode: null, note: 'x' },
      ids,
    );
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      confirmedZone: 'red',
      overrideReasonCode: null,
      overrideNote: null,
    });
    expect(r.body).not.toHaveProperty('overrideReason');
  });

  it('lowering needs a reason code and sends the code and the note', () => {
    expect(
      buildTriage(form(), result('yellow'), { zone: 'green', reasonCode: null }, ids).errors,
    ).toEqual(['reason']);
    const r = buildTriage(
      form(),
      result('yellow'),
      { zone: 'green', reasonCode: 'remeasured_normal', note: '  96% on re-check ' },
      ids,
    );
    expect(r.errors).toEqual([]);
    expect(r.body).toMatchObject({
      confirmedZone: 'green',
      overrideReasonCode: 'remeasured_normal',
      overrideNote: '96% on re-check',
    });
  });

  it('clinical judgement and other need a note', () => {
    for (const reasonCode of ['clinical_judgement', 'other'] as const) {
      expect(
        buildTriage(form(), result('yellow'), { zone: 'green', reasonCode, note: ' ' }, ids).errors,
      ).toEqual(['note']);
    }
  });

  it('only a doctor may lower Red', () => {
    const decision = { zone: 'yellow', reasonCode: 'wrong_reading' } as const;
    expect(buildTriage(form(), result('red'), decision, ids).errors).toEqual(['lowerRed']);
    expect(buildTriage(form(), result('red'), { ...decision, doctor: true }, ids).errors).toEqual(
      [],
    );
  });

  it('needs a temperature, or "could not measure" only for a Red suggestion', () => {
    expect(
      buildTriage(form({ temperature: '' }), result('green'), { zone: null, reasonCode: null }, ids)
        .errors,
    ).toEqual(['temperature']);
    expect(
      buildTriage(
        form({ temperature: '', temperatureNotMeasured: true }),
        result('green'),
        { zone: null, reasonCode: null },
        ids,
      ).errors,
    ).toEqual(['temperature']);
    const red = buildTriage(
      form({ temperature: '', temperatureNotMeasured: true }),
      result('red'),
      { zone: null, reasonCode: null },
      ids,
    );
    expect(red.errors).toEqual([]);
    expect(red.body?.inputs).toMatchObject({ temperatureC: null, temperatureNotMeasured: true });
  });

  it('never saves a temperature that needs a second look: unit slip, out of range, unreadable', () => {
    const errors = (temperature: string, temperatureUnit: 'F' | 'C') =>
      buildTriage(
        form({ temperature, temperatureUnit }),
        result('green'),
        { zone: null, reasonCode: null },
        ids,
      ).errors;
    expect(errors('37.4', 'F')).toEqual(['temperature']);
    expect(errors('99.1', 'C')).toEqual(['temperature']);
    expect(errors('60', 'F')).toEqual(['temperature']);
    expect(errors('99.25', 'F')).toEqual(['temperature']);
    expect(errors('37.4', 'C')).toEqual([]);
    expect(errors('99.3', 'F')).toEqual([]);
  });

  it('needs age and sex: the confirm-patient step shows them and the rules read them', () => {
    expect(
      buildTriage(
        form({ age: '', sex: null }),
        result('red'),
        { zone: null, reasonCode: null },
        ids,
      ).errors,
    ).toEqual(['age', 'sex']);
  });

  it('carries the slip token for a token-linked stub', () => {
    expect(
      buildTriage(
        form(),
        result('red'),
        { zone: null, reasonCode: null },
        { ...ids, stubToken: 'T2-07' },
      ).body,
    ).toMatchObject({
      stubToken: 'T2-07',
    });
  });
});

describe('complaintGroups (form items from the rule version, in form order)', () => {
  it('lists Medical and Trauma items with the form wording', () => {
    const groups = complaintGroups(ruleSet);
    expect(groups.map((g) => g.title)).toEqual(['Medical', 'Trauma']);
    const medical = groups[0].sections.flatMap((s) => s.items);
    const trauma = groups[1].sections.flatMap((s) => s.items);
    expect(medical.length).toBe(38);
    expect(trauma.length).toBe(30);
    expect(medical.every((i) => i.list === 'complaints')).toBe(true);
    expect(new Set(trauma.map((i) => i.list))).toEqual(new Set(['injuries', 'mechanism']));
    expect(groups[0].sections[0].title).toMatch(/^RED/);
  });

  it('is empty for a missing rule version', () => {
    expect(complaintGroups(null)).toEqual([]);
  });
});

describe('listHeading (a G.O. list title in words, never its section code)', () => {
  it('keeps the zone and drops the form letter', () => {
    expect(listHeading('RED — B. MEDICAL — FAST TRACK')).toEqual({
      zone: 'red',
      label: 'Red · Medical: fast track',
    });
    expect(listHeading('GREEN — B. MEDICAL')).toEqual({ zone: 'green', label: 'Green · Medical' });
    expect(listHeading('YELLOW — C. TRAUMA — Injuries Identified')).toEqual({
      zone: 'yellow',
      label: 'Yellow · Trauma: injuries identified',
    });
    expect(listHeading('RED — Mechanism of Injury')?.label).toBe('Red · Mechanism of injury');
  });

  it('a title with no zone is not given one', () => {
    expect(listHeading('Gap fill (provisional)')).toBeNull();
  });

  it('every list title of rule version 2 reads without a section code', () => {
    const titles = complaintGroups(ruleSet).flatMap((g) => g.sections.map((s) => s.title));
    for (const t of titles) expect(listHeading(t)?.label ?? t).not.toMatch(/\b[A-C]\.\s/);
  });
});

describe('sectionsMissing (the form sections the nav marks as still needed)', () => {
  it('maps each rule input to its A–E section', () => {
    expect([...sectionsMissing(['spo2', 'avpuOrGcs', 'cervicalSpine'])].sort()).toEqual([
      'b',
      'd',
      'inj',
    ]);
    expect(sectionsMissing(['ageMonths', 'pregnancy'])).toEqual(new Set(['id']));
  });

  it('an input it does not know marks no section rather than a wrong one', () => {
    expect(sectionsMissing(['somethingNew'])).toEqual(new Set());
  });
});

describe('isUndecided (incomplete with nothing left to enter)', () => {
  const e = (over: Partial<Evaluation>): Evaluation => ({ ...result('incomplete'), ...over });

  it('is true only when the rules are incomplete and nothing is missing or invalid', () => {
    expect(isUndecided(e({}), [])).toBe(true);
    expect(isUndecided(e({}), ['spo2'])).toBe(false);
    expect(isUndecided(e({ invalidInputs: ['gcs'] }), [])).toBe(false);
  });

  it('never applies to a suggested zone', () => {
    for (const z of ['red', 'yellow', 'green'] as const)
      expect(isUndecided(result(z), [])).toBe(false);
  });
});

describe('isLowering (ADR 0023)', () => {
  it('is a less urgent zone than the suggestion, incomplete counting as Yellow', () => {
    expect(isLowering('red', 'yellow')).toBe(true);
    expect(isLowering('yellow', 'green')).toBe(true);
    expect(isLowering('incomplete', 'green')).toBe(true);
    expect(isLowering('incomplete', 'yellow')).toBe(false);
    expect(isLowering('green', 'red')).toBe(false);
    expect(isLowering('yellow', 'yellow')).toBe(false);
  });
});
