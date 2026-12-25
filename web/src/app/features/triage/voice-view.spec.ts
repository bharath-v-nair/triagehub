import { describe, expect, it } from 'vitest';
import { blankTriage } from './triage-command';
import {
  type VoiceReply,
  type VoiceValue,
  emptyText,
  fieldsOf,
  inForm,
  leftEmpty,
  rows,
  useValue,
} from './voice-view';

const value = (
  sign: VoiceValue['sign'],
  v: string,
  unit: VoiceValue['unit'] = null,
): VoiceValue => ({
  sign,
  value: v,
  unit,
  heard: `${sign} ${v}`,
  note: null,
  soundsLike: null,
});
const reply = (values: VoiceValue[], refused: VoiceReply['refused'] = []): VoiceReply => ({
  callId: '0190a000-0000-7000-8000-000000000001',
  outcome: values.length ? 'read' : 'nothing',
  readBy: 'model',
  values,
  refused,
});

describe('voice entry, what the nurse sees', () => {
  it('lists the values in the order of the form, with their units', () => {
    const r = reply([
      value('temperature', '100.8', 'F'),
      value('heartRate', '98'),
      value('spo2', '88'),
    ]);
    expect(rows(r, blankTriage()).map((x) => `${x.name} ${x.shown}`)).toEqual([
      'SpO₂ 88 %',
      'Pulse 98 /min',
      'Temperature 100.8 °F',
    ]);
  });

  it('shows what stands in the form, also a finding without a number', () => {
    const f = { ...blankTriage(), noPulse: true, spo2: '92', temperatureNotMeasured: true };
    expect(inForm(f, 'heartRate')).toBe('No pulse felt');
    expect(inForm(f, 'temperature')).toBe('Could not measure');
    expect(rows(reply([value('spo2', '92')]), f)[0].same).toBe(true);
    expect(rows(reply([value('spo2', '88')]), f)[0]).toMatchObject({ current: '92', same: false });
  });

  it('37 °C is not the same as 37 °F', () => {
    const f = { ...blankTriage('F'), temperature: '37' };
    expect(rows(reply([value('temperature', '37', 'C')]), f)[0].same).toBe(false);
  });

  it('a used value takes the place of the finding, and the temperature brings its unit', () => {
    const f = { ...blankTriage('F'), noPulse: true, temperatureNotMeasured: true };
    expect(useValue(f, value('heartRate', '98'))).toMatchObject({
      heartRate: '98',
      noPulse: false,
    });
    expect(useValue(f, value('temperature', '38.2', 'C'))).toMatchObject({
      temperature: '38.2',
      temperatureUnit: 'C',
      temperatureNotMeasured: false,
    });
    expect(useValue(f, value('avpu', 'voice')).avpu).toBe('voice');
  });

  it('an undo brings back all that the value replaced', () => {
    const f = { ...blankTriage('F'), noPulse: true, temperatureNotMeasured: true, spo2: '92' };
    for (const v of [
      value('heartRate', '98'),
      value('temperature', '38.2', 'C'),
      value('spo2', '88'),
    ])
      expect({ ...useValue(f, v), ...fieldsOf(f, v.sign) }).toEqual(f);
  });

  it('changes nothing else in the form', () => {
    const f = { ...blankTriage(), spo2: '92', complaints: ['fever'] };
    expect(useValue(f, value('systolicBp', '150'))).toEqual({ ...f, systolicBp: '150' });
  });

  it('names each sign that stays empty, with the reason', () => {
    const r = reply(
      [],
      [
        { sign: 'painScore', problem: 'sign_not_named' },
        { sign: 'heartRate', problem: 'not_sure' },
      ],
    );
    expect(leftEmpty(r).map((x) => `${x.name}: ${x.why}`)).toEqual([
      'Pulse: some words near the number were not clear.',
      'Pain score: no number was said clearly for this reading.',
    ]);
    expect(emptyText(r)).toContain('clear enough');
    expect(emptyText(reply([]))).toContain('No reading was found');
    // Nobody asked an AI, so the text blames none.
    const failed = { ...reply([]), outcome: 'unavailable' as const };
    expect(emptyText({ ...failed, readBy: 'rules' })).not.toContain('AI');
    expect(emptyText({ ...failed, readBy: 'rules_fallback' })).toContain('the AI did not answer');
  });
});
