import { label } from '../../core/labels';
import { ITEMS } from './form-items';
import {
  type PaperValues,
  type Draft,
  blank,
  daysFor,
  findItems,
  problemOf,
  reading,
  settled,
  take,
  timeOf,
  toDraft,
  toValues,
  written,
} from './paper-view';

const paper: PaperValues = {
  day: '2026-08-03',
  arrivedAt: '2026-08-03T18:20:00Z',
  examinedAt: '2026-08-03T18:40:00Z',
  ageMonths: 480,
  sex: 'male',
  spo2: 98,
  temperatureC: 37.2,
  ticked: ['fever', 'headache'],
  zone: 'yellow',
};

describe('the paper form', () => {
  it('sends a blank as nothing, never as zero', () => {
    expect(toValues(blank('2026-08-03'))).toEqual({ day: '2026-08-03' });
    expect(toValues({ ...blank('2026-08-03'), text: { spo2: ' ', zone: '' } })).toEqual({
      day: '2026-08-03',
    });
  });

  it('keeps a time after midnight on the next day, in Indian time', () => {
    const draft = toDraft(paper);
    expect(draft.clocks.arrivedAt).toEqual({ time: '23:50', plus: 0 });
    expect(draft.clocks.examinedAt).toEqual({ time: '00:10', plus: 1 });
    expect(toValues(draft).examinedAt).toBe('2026-08-04T00:10:00+05:30');
  });

  it('gives back what it was given', () => {
    const back = toValues(toDraft(paper));
    expect({ ...back, arrivedAt: null, examinedAt: null }).toEqual({
      ...paper,
      arrivedAt: null,
      examinedAt: null,
    });
    expect(Date.parse(back.examinedAt!)).toBe(Date.parse(paper.examinedAt!));
  });

  it('keeps the months of a small child', () => {
    expect(toDraft({ day: '2026-08-03', ageMonths: 7 })).toMatchObject({
      age: '7',
      ageUnit: 'months',
    });
    expect(toValues({ ...blank('2026-08-03'), age: '7', ageUnit: 'months' }).ageMonths).toBe(7);
    expect(toValues({ ...blank('2026-08-03'), age: '0' }).ageMonths).toBe(0);
  });

  it('stops only for a missing date and for letters in a number', () => {
    const day = '2026-08-03';
    expect(problemOf(blank())?.field).toBe('day');
    const wrong = (change: Partial<Draft>) => problemOf({ ...blank(day), ...change });
    expect(wrong({ text: { spo2: '9o' } })).toMatchObject({ field: 'spo2' });
    expect(wrong({ text: { grbsMgDl: '110.5' } })?.text).toContain('whole number');
    expect(wrong({ age: '1,1' })?.field).toBe('ageMonths');
    expect(wrong({ age: '1,5' })).toBeNull();
    expect(toValues({ ...blank(day), age: '1,5' }).ageMonths).toBe(18);
    expect(wrong({ clocks: { examinedAt: { time: '25:10', plus: 0 } } })?.field).toBe('examinedAt');
    const period = { from: '2026-07-01', to: '2026-08-02' };
    expect(problemOf(blank(day), period)?.text).toBe(
      'Date: the paper period is 1 Jul 2026 to 2 Aug 2026.',
    );
    expect(
      problemOf({ ...blank('2026-08-03'), text: { spo2: '9', temperatureC: '37,2' } }),
    ).toBeNull();
    expect(toValues({ ...blank('2026-08-03'), text: { temperatureC: '37,2' } }).temperatureC).toBe(
      37.2,
    );
  });

  it('takes a temperature in the unit of the paper and never guesses it', () => {
    const at = (text: string, fahrenheit: boolean) => ({
      ...blank('2026-08-03'),
      text: { temperatureC: text },
      fahrenheit,
    });
    expect(problemOf(at('98.6', false))?.text).toContain('Check the unit');
    expect(problemOf(at('37', true))?.text).toContain('Check the unit');
    expect(toValues(at('98.6', true)).temperatureC).toBe(37);
    expect(toValues(at('101', true)).temperatureC).toBe(38.33);
  });

  it('reads a time typed in a hurry, on the 24-hour clock only', () => {
    expect(['1405', '14:05', '14.05', '905'].map(timeOf)).toEqual([
      '14:05',
      '14:05',
      '14:05',
      '09:05',
    ]);
    expect(['24:00', '1260', '2 pm', '14'].map(timeOf)).toEqual([null, null, null, null]);
  });

  it('keeps the moment of a time that did not differ, when the date is corrected', () => {
    // First entry: 3 Aug, seen at 00:30 the next day. Second: 4 Aug, 00:30 the same day. Only the date differs.
    const second = { day: '2026-08-04', examinedAt: '2026-08-03T19:00:00Z', spo2: 98 };
    const draft = take(toDraft(second), 'day', { day: '2026-08-03' });
    expect(settled(second, draft, ['day'])).toEqual({ ...second, day: '2026-08-03' });
  });

  it('settles an open field as answered, also as blank, before the date is there', () => {
    const second = { day: '2026-08-04', examinedAt: '2026-08-03T19:00:00Z', spo2: 98 };
    const draft = { ...toDraft(second), day: '', text: {} };
    expect(() => toValues(draft)).not.toThrow();
    expect(settled(second, { ...draft, day: '2026-08-04' }, ['day', 'spo2'])).toEqual({
      ...second,
      spo2: null,
    });
    expect(written(draft, 'spo2')).toBe('');
    expect(written(draft, 'examinedAt')).toBe('00:30 0');
  });

  it('shows of two lists of boxes only what differs', () => {
    const [a, b] = [{ day: '2026-08-03', ticked: ['headache'] }, paper];
    expect(reading('ticked', a, b)).toBe('Nothing more. Same in both: 1.');
    expect(reading('ticked', b, a)).toBe('Only here: Fever. Same in both: 1.');
  });

  it('offers the days that the server accepts, and the one that is there', () => {
    expect(daysFor('arrivedAt', 0)).toEqual([0]);
    expect(daysFor('examinedAt', -1)).toEqual([-1, 0, 1]);
    expect(daysFor('dispositionAt', 0)).toHaveLength(31);
  });

  it('finds a box by any of its words, the first word first', () => {
    expect(findItems(ITEMS, 'fever')[0]).toBe('fever');
    expect(findItems(ITEMS, 'chest p')[0]).toBe('chest_pain');
    expect(findItems(ITEMS, 'fever delir')).toEqual(['high_grade_fever_with_delirium']);
    expect(findItems(ITEMS, ' ')).toEqual([]);
  });

  it('has each box of the form once, with words', () => {
    expect(new Set(ITEMS).size).toBe(ITEMS.length);
    expect(ITEMS.length).toBe(82);
    for (const item of ITEMS) expect(label(item)).not.toContain('_');
  });

  it('reads two entries in words and takes one of them', () => {
    expect(reading('spo2', paper)).toBe('98 %');
    expect(reading('spo2', { day: paper.day })).toBe('Blank');
    expect(reading('examinedAt', paper)).toBe('00:10, next day');
    expect(reading('ageMonths', paper)).toBe('40 years');
    expect(reading('ticked', paper)).toBe('Fever, Headache');
    const draft = toDraft({ day: paper.day, spo2: 89 });
    expect(toValues(take(draft, 'spo2', paper)).spo2).toBe(98);
    expect(toValues(take(toDraft(paper), 'spo2', { day: paper.day })).spo2).toBeUndefined();
    expect(toValues(take(draft, 'ticked', paper)).ticked).toEqual(['fever', 'headache']);
  });
});
