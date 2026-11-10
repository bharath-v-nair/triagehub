import { triageFindings } from './labels';

describe('triageFindings (S5 read-only triage, ADR 0017 §4)', () => {
  it('shows "No pulse felt" only when it was ticked, never "No" for a blank (H24)', () => {
    expect(triageFindings({ heartRate: null, noPulse: true })).toEqual([
      { key: 'noPulse', label: 'No pulse felt', value: 'Yes' },
    ]);
    expect(triageFindings({ heartRate: 80, noPulse: false })).toEqual([
      { key: 'heartRate', label: 'Pulse', value: '80' },
    ]);
  });

  it('shows the cervical-spine answer in words and drops the version 1 tick box beside it', () => {
    expect(triageFindings({ cervicalSpine: 'not_assessed', cervicalSpineInjury: null })).toEqual([
      { key: 'cervicalSpine', label: 'Suspected cervical spine injury', value: 'Not assessed' },
    ]);
    expect(
      triageFindings({ cervicalSpine: 'suspected', cervicalSpineInjury: true }).map((f) => f.value),
    ).toEqual(['Yes, suspected']);
    expect(
      triageFindings({ cervicalSpine: 'no', cervicalSpineInjury: false }).map((f) => f.value),
    ).toEqual(['No']);
  });

  it('keeps a version 1 triage as it was recorded', () => {
    expect(triageFindings({ cervicalSpineInjury: false })).toEqual([
      { key: 'cervicalSpineInjury', label: 'Cervical spine injury', value: 'No' },
    ]);
  });

  it('shows coded answers and ticked items in words, and age in years', () => {
    expect(
      triageFindings({
        sex: 'male',
        pregnancy: 'not_applicable',
        airway: 'patent',
        avpu: 'alert',
        injuries: ['flail_chest_paradoxical_respiration', 'pelvic_fracture'],
        ageMonths: 445,
      }).map((f) => [f.label, f.value]),
    ).toEqual([
      ['Sex', 'Male'],
      ['Pregnancy', 'Not applicable'],
      ['Airway', 'Patent'],
      ['AVPU', 'Alert'],
      ['Injuries', 'Flail chest / paradoxical respiration, Pelvic fracture'],
      ['Age', '37 y'],
    ]);
    expect(triageFindings({ ageMonths: 7 })[0]!.value).toBe('7 months');
  });

  it('keeps what the nurse typed as written, never read as a code', () => {
    expect(
      triageFindings({ otherComplaint: 'pain', drugAllergy: 'voice', avpu: 'pain' }).map(
        (f) => f.value,
      ),
    ).toEqual(['pain', 'voice', 'Responds to pain']);
  });

  it('shows the temperature in the unit it was entered in and leaves out blanks', () => {
    expect(
      triageFindings({ temperatureC: 37.39, temperatureUnit: 'F', spo2: null, complaints: [] }),
    ).toEqual([{ key: 'temperatureC', label: 'Temperature', value: '99.3 °F' }]);
  });
});
