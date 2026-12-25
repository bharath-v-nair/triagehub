import { blank, toValues } from './paper-view';
import { type PhotoReply, coverOf, decisions, itemsOf, put, toLookUp } from './photo-view';

const REPLY: PhotoReply = {
  callId: 'c',
  outcome: 'read',
  proposals: [
    { field: 'day', value: '2026-08-03', unit: null },
    { field: 'examinedAt', value: '10:12', unit: null },
    { field: 'age', value: '9', unit: 'months' },
    { field: 'sex', value: 'female', unit: null },
    { field: 'spo2', value: '93', unit: null },
    { field: 'temperature', value: '98.6', unit: 'F' },
  ],
  boxes: ['chest_pain', 'fever'],
  unreadable: ['systolicBp', 'temperature'],
  unsureBoxes: ['vertigo'],
};

describe('photo of a paper form', () => {
  it('shows each reading in words', () => {
    expect(itemsOf(REPLY).map((i) => `${i.label}: ${i.text}`)).toEqual([
      'Date: 3 Aug 2026',
      'Time of examination: 10:12',
      'Age: 9 months',
      'Sex: F',
      'SpO₂: 93 %',
      'Temperature: 98.6 °F',
      'Ticked box: Chest pain',
      'Ticked box: Fever',
    ]);
    expect(toLookUp(REPLY)).toEqual(['SBP', 'Temperature', 'Box “Vertigo”']);
  });

  it('puts confirmed items in the draft, and nothing else', () => {
    const items = itemsOf(REPLY);
    expect(toValues(items.reduce(put, blank()))).toEqual({
      day: '2026-08-03',
      examinedAt: '2026-08-03T10:12:00+05:30',
      ageMonths: 9,
      sex: 'female',
      spo2: 93,
      temperatureC: 37,
      ticked: ['chest_pain', 'fever'],
    });
    expect(toValues(put(blank('2026-08-03'), items[4]))).toEqual({ day: '2026-08-03', spo2: 93 });
  });

  it('records the boxes as one field: accepted, edited or rejected', () => {
    const items = itemsOf(REPLY).slice(4);
    const said = (...right: boolean[]) =>
      decisions(items, new Map(items.map((i, n) => [i.id, right[n]])))
        .map((d) => d.decision)
        .join();
    expect(said(true, false, true, true)).toBe('accepted,rejected,accepted');
    expect(said(true, true, true, false)).toBe('accepted,accepted,edited');
    expect(said(true, true, false, false)).toBe('accepted,accepted,rejected');
  });

  it('makes a cover from any two corners and keeps it in the picture', () => {
    expect(coverOf({ x: 40, y: 9 }, { x: -5, y: 4 })).toEqual({ x: 0, y: 4, w: 40, h: 5 });
  });
});
