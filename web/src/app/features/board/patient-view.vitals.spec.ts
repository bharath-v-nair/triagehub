import ruleSet2 from '../../../../../rules/v2/rule-set.json';
import { flagReadings, groupReadings, hasInjury, readingLine } from './patient-view.vitals';

const adult = { ageMonths: 45 * 12, sex: 'male', pregnancy: 'not_applicable' };

describe('flagReadings (the rule version decides what is abnormal)', () => {
  it('flags a value outside a Red limit, with the rule wording, and leaves normal values alone', () => {
    const flags = flagReadings(ruleSet2, {
      ...adult,
      spo2: 90,
      respiratoryRate: 19,
      heartRate: 70,
    })!;
    expect(flags.get('spo2')).toEqual({
      tone: 'abnormal',
      word: 'Abnormal',
      reasons: ['SpO₂ <95%'],
    });
    expect(flags.has('respiratoryRate')).toBe(false);
    expect(flags.has('heartRate')).toBe(false);
  });

  it('uses the age band the rules use: a pulse of 124 is normal at 4 months, abnormal at 45 years', () => {
    const baby = flagReadings(ruleSet2, { ageMonths: 4, sex: 'female', heartRate: 124 })!;
    expect(baby.has('heartRate')).toBe(false);
    expect(flagReadings(ruleSet2, { ...adult, heartRate: 124 })!.get('heartRate')?.tone).toBe(
      'abnormal',
    );
  });

  it('uses the pregnancy limits only for a pregnant woman', () => {
    const preg = { ageMonths: 340, sex: 'female', pregnancy: 'pregnant' };
    expect(flagReadings(ruleSet2, { ...preg, fetalHeartRate: 172 })!.get('fetalHeartRate')).toEqual(
      expect.objectContaining({ tone: 'abnormal' }),
    );
    expect(flagReadings(ruleSet2, { ...preg, systolicBp: 164 })!.has('systolicBp')).toBe(true);
  });

  it('marks a rule alert as "Check" (GRBS 54–69), and a value the rules cannot read as "Check" too', () => {
    const flags = flagReadings(ruleSet2, { ...adult, grbsMgDl: 64, gcs: 'fifteen' })!;
    expect(flags.get('grbsMgDl')).toEqual({
      tone: 'check',
      word: 'Check',
      reasons: ['GRBS < 70 mg/dL'],
    });
    expect(flags.get('gcs')?.tone).toBe('check');
  });

  it('flags a reading that crosses a limit only together with another input (SBC with a suspected neck injury)', () => {
    const flags = flagReadings(ruleSet2, {
      ...adult,
      cervicalSpine: 'suspected',
      singleBreathCount: 12,
    })!;
    expect(flags.get('singleBreathCount')?.tone).toBe('abnormal');
    expect(flags.get('singleBreathCount')?.reasons.join()).toMatch(/SBC/i);
  });

  it('flags each reading of an either-or limit, even when the other one alone would fire it (AVPU P and GCS 8)', () => {
    const flags = flagReadings(ruleSet2, { ...adult, avpu: 'pain', gcs: 8 })!;
    expect(flags.get('avpu')?.tone).toBe('abnormal');
    expect(flags.get('gcs')?.tone).toBe('abnormal');
  });

  it('returns null without a usable rule version, so nothing is shown as checked-normal', () => {
    expect(flagReadings(null, { ...adult, spo2: 80 })).toBeNull();
    expect(flagReadings({ rules: [{ id: 'x', zone: 'red' }] }, { ...adult, spo2: 80 })).toBeNull();
  });
});

describe('groupReadings (A → E, then what applies)', () => {
  const medical = {
    ...adult,
    airway: 'patent',
    stridor: false,
    respiratoryRate: 28,
    spo2: 90,
    heartRate: 70,
    systolicBp: 133,
    diastolicBp: 65,
    avpu: 'alert',
    gcs: 15,
    grbsMgDl: 146,
    temperatureC: 37.6,
    temperatureUnit: 'C',
    cervicalSpineInjury: false,
    complaints: ['chest_pain'],
    drugAllergy: 'Penicillin',
    fetalHeartRate: null,
  };

  it('orders airway, breathing, circulation, disability, exposure, with BP as one reading', () => {
    const g = groupReadings(medical, flagReadings(ruleSet2, medical));
    expect(g.map((x) => x.letter)).toEqual(['A', 'B', 'C', 'D', 'E']);
    expect(g[1]!.items.map((i) => [i.label, i.value, i.unit])).toEqual([
      ['RR', '28', '/min'],
      ['SpO₂', '90', '%'],
    ]);
    expect(g[2]!.items.map((i) => [i.label, i.value, i.unit, i.numeric])).toEqual([
      ['Pulse', '70', '/min', true],
      ['BP', '133/65', 'mmHg', true],
    ]);
    expect(g[3]!.items[0]).toEqual(expect.objectContaining({ value: 'Alert', numeric: false }));
    expect(g[4]!.items[0]).toEqual(expect.objectContaining({ value: '37.6', unit: '°C' }));
    expect(g[3]!.items.map((i) => i.label)).toEqual(['AVPU', 'GCS', 'GRBS']);
    expect(g[1]!.items.every((i) => i.flag?.tone === 'abnormal')).toBe(true);
  });

  it('leaves out the header items, pregnancy for a man and injury for a medical complaint', () => {
    const ids = groupReadings(medical, null).map((x) => x.id);
    expect(ids).not.toContain('pregnancy');
    expect(ids).not.toContain('injury');
    const keys = groupReadings(medical, null).flatMap((x) => x.items.map((i) => i.key));
    for (const k of ['sex', 'ageMonths', 'complaints', 'drugAllergy', 'pregnancy'])
      expect(keys).not.toContain(k);
  });

  it('shows pregnancy and injury when they apply, and keeps any unknown input in "Other"', () => {
    const preg = {
      ...medical,
      sex: 'female',
      pregnancy: 'pregnant',
      gestationWeeks: 32,
      fetalHeartRate: 172,
    };
    const g = groupReadings({ ...preg, injuries: ['pelvic_fracture'], newThing: 4 }, null);
    expect(g.find((x) => x.id === 'pregnancy')!.items.map((i) => `${i.value} ${i.unit}`)).toEqual([
      '32 weeks',
      '172 /min',
    ]);
    expect(g.find((x) => x.id === 'injury')!.items.map((i) => i.key)).toEqual([
      'injuries',
      'cervicalSpineInjury',
    ]);
    expect(g.find((x) => x.id === 'other')!.items).toEqual([
      expect.objectContaining({ key: 'newThing', value: '4' }),
    ]);
  });

  it('flags BP when either number crosses a limit', () => {
    const i = { ...adult, systolicBp: 120, diastolicBp: 125 };
    const bp = groupReadings(i, flagReadings(ruleSet2, i))
      .flatMap((x) => x.items)
      .find((x) => x.key === 'bp')!;
    expect(bp.flag?.reasons).toEqual(['DBP >120 mmHg']);
  });

  it('a one-line summary puts flagged readings first', () => {
    const line = readingLine(groupReadings(medical, flagReadings(ruleSet2, medical)));
    expect(line.slice(0, 2).map((r) => r.key)).toEqual(['respiratoryRate', 'spo2']);
  });

  it('shows the injury group for a flagged injury value even without a trauma history, never hiding it', () => {
    const inputs = { ...adult, burnBsaPercent: -3 };
    const g = groupReadings(inputs, flagReadings(ruleSet2, inputs));
    const injury = g.find((x) => x.id === 'injury');
    expect(injury?.items.map((i) => [i.key, i.flag?.tone])).toEqual([['burnBsaPercent', 'check']]);
  });

  it('hasInjury: a mechanism, an injury, a fall or a suspected cervical spine', () => {
    expect(hasInjury(medical)).toBe(false);
    expect(hasInjury({ mechanism: ['roll_over_injury'] })).toBe(true);
    expect(hasInjury({ cervicalSpine: 'suspected' })).toBe(true);
    expect(hasInjury({ fallStairs: 0 })).toBe(false);
  });
});
