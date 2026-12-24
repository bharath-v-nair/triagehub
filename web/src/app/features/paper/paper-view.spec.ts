import { label } from '../../core/labels';
import { ITEMS } from './form-items';
import {
  type PaperValues,
  blank,
  findItems,
  problemOf,
  reading,
  take,
  toDraft,
  toValues,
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
    expect(problemOf(blank())).toContain('date');
    expect(problemOf({ ...blank('2026-08-03'), text: { spo2: '9o' } })).toContain('number');
    expect(
      problemOf({ ...blank('2026-08-03'), text: { spo2: '9', temperatureC: '37,2' } }),
    ).toBeNull();
    expect(toValues({ ...blank('2026-08-03'), text: { temperatureC: '37,2' } }).temperatureC).toBe(
      37.2,
    );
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
