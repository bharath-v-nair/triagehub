import { describe, expect, it, vi } from 'vitest';
import { BrowserSpeech, type Recognition, joinSegments } from './speech';

const seg = (transcript: string, isFinal = true) => ({ isFinal, 0: { transcript } });

class FakeSpeech extends BrowserSpeech {
  readonly rec: Recognition = {
    lang: '',
    continuous: false,
    interimResults: false,
    onresult: null,
    onerror: null,
    onend: null,
    start: vi.fn(),
    stop: vi.fn(),
    abort: vi.fn(),
  };
  protected override create() {
    return this.rec;
  }
}

describe('speech to text', () => {
  it('joins the finished parts and leaves out words that may still change', () => {
    const parts = [seg('pulse 98 '), seg(' BP 140 over 90'), seg('sugar 1', false)];
    expect(joinSegments(parts, true)).toBe('pulse 98 BP 140 over 90');
    expect(joinSegments(parts, false)).toBe('pulse 98 BP 140 over 90 sugar 1');
  });

  it('keeps only the longest of a growing part, as some Android browsers send it', () => {
    expect(joinSegments([seg('pulse'), seg('pulse 98'), seg('pulse 98 SpO2 94')], true)).toBe(
      'pulse 98 SpO2 94',
    );
  });

  it('does not swallow a second number: "pulse 9" and "pulse 98" are two readings', () => {
    expect(joinSegments([seg('pulse 9'), seg('pulse 98')], true)).toBe('pulse 9 pulse 98');
  });

  it('gives the finished words once, with the language that was asked for', () => {
    const speech = new FakeSpeech();
    const ended = vi.fn();
    speech.listen('ml-IN', { heard: vi.fn(), ended }).stop();
    speech.rec.onresult?.({ results: [seg('pulse 98')] });
    speech.rec.onend?.();
    speech.rec.onend?.();
    expect(speech.rec.lang).toBe('ml-IN');
    expect(ended.mock.calls).toEqual([['pulse 98', null]]);
  });

  it.each([
    ['not-allowed', 'blocked'],
    ['audio-capture', 'no_microphone'],
    ['network', 'no_service'],
    ['language-not-supported', 'language'],
    ['no-speech', null],
    ['something-new', 'failed'],
  ])('names the problem %s', (error, problem) => {
    const speech = new FakeSpeech();
    const ended = vi.fn();
    speech.listen('en-IN', { heard: vi.fn(), ended });
    speech.rec.onerror?.({ error });
    speech.rec.onend?.();
    expect(ended).toHaveBeenCalledWith('', problem);
  });

  it('shows a last part that was not finished, and says that it was cut off', () => {
    const speech = new FakeSpeech();
    const ended = vi.fn();
    speech.listen('en-IN', { heard: vi.fn(), ended });
    speech.rec.onresult?.({ results: [seg('pulse 98'), seg('SpO2 8', false)] });
    speech.rec.onend?.();
    expect(ended).toHaveBeenCalledWith('pulse 98 SpO2 8', 'cut_off');
  });

  it('does not wait for ever for a recogniser that never ends', () => {
    vi.useFakeTimers();
    const speech = new FakeSpeech();
    const ended = vi.fn();
    speech.listen('en-IN', { heard: vi.fn(), ended }).stop();
    vi.advanceTimersByTime(3001);
    vi.useRealTimers();
    expect(ended).toHaveBeenCalledTimes(1);
    expect(speech.rec.abort).toHaveBeenCalled();
  });

  it('says nothing more after a cancel', () => {
    const speech = new FakeSpeech();
    const ended = vi.fn();
    const heard = vi.fn();
    speech.listen('en-IN', { heard, ended }).cancel();
    speech.rec.onresult?.({ results: [seg('pulse 98')] });
    speech.rec.onend?.();
    expect(speech.rec.abort).toHaveBeenCalled();
    expect(heard).not.toHaveBeenCalled();
    expect(ended).not.toHaveBeenCalled();
  });
});
