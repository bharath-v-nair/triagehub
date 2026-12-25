import { Injectable } from '@angular/core';

export type SpeechLang = 'en-IN' | 'ml-IN';
export type SpeechProblem = 'blocked' | 'no_microphone' | 'no_service' | 'language' | 'failed';

export interface SpeechHandlers {
  /** The words so far, also the ones that may still change: for the screen only. */
  heard(text: string): void;
  /** Listening is over. `text` holds only finished words; with a problem it may be cut off, so it is not read by itself. */
  ended(text: string, problem: SpeechProblem | null): void;
}

export interface Listening {
  /** Finish: the words said so far come back through `ended`. */
  stop(): void;
  /** Throw the words away: no handler is called again. */
  cancel(): void;
}

/** Turns speech into text (ADR 0048). Behind a class of its own, so another recogniser can take the place of the browser's. */
export abstract class Speech {
  abstract supported(): boolean;
  abstract listen(lang: SpeechLang, handlers: SpeechHandlers): Listening;
}

interface Segment {
  readonly isFinal: boolean;
  readonly 0: { readonly transcript: string };
}
export interface Recognition {
  lang: string;
  continuous: boolean;
  interimResults: boolean;
  onresult: ((e: { results: ArrayLike<Segment> }) => void) | null;
  onerror: ((e: { error: string }) => void) | null;
  onend: (() => void) | null;
  start(): void;
  stop(): void;
  abort(): void;
}

/**
 * One text from the segments. Some Android browsers send a growing segment again and again ("pulse", "pulse 98"): the
 * longer one takes the place of the shorter one, so that a number is not heard twice.
 */
export function joinSegments(results: ArrayLike<Segment>, finalOnly: boolean): string {
  const parts: string[] = [];
  for (const r of Array.from(results)) {
    if (finalOnly && !r.isFinal) continue;
    const text = r[0].transcript.trim();
    if (!text) continue;
    const last = parts.at(-1);
    if (last !== undefined && (text === last || text.startsWith(`${last} `))) parts.pop();
    parts.push(text);
  }
  return parts.join(' ');
}

const PROBLEM: Record<string, SpeechProblem | null> = {
  'not-allowed': 'blocked',
  'service-not-allowed': 'blocked',
  'audio-capture': 'no_microphone',
  network: 'no_service',
  'language-not-supported': 'language',
  // Silence is no fault: the panel says that nothing was heard.
  'no-speech': null,
};

/** The speech recognition of the browser. Chrome and Edge send the sound to their makers, so it is for demo data only. */
@Injectable()
export class BrowserSpeech extends Speech {
  protected create(): Recognition | null {
    const w = window as unknown as Record<string, (new () => Recognition) | undefined>;
    const Type = w['SpeechRecognition'] ?? w['webkitSpeechRecognition'];
    return Type ? new Type() : null;
  }

  supported(): boolean {
    return 'SpeechRecognition' in window || 'webkitSpeechRecognition' in window;
  }

  listen(lang: SpeechLang, handlers: SpeechHandlers): Listening {
    const rec = this.create();
    let problem: SpeechProblem | null = null;
    let results: ArrayLike<Segment> = [];
    let over = false;
    const end = () => {
      if (over) return;
      over = true;
      handlers.ended(joinSegments(results, true), problem);
    };
    if (!rec) {
      problem = 'failed';
      queueMicrotask(end);
      return { stop: () => undefined, cancel: () => (over = true) };
    }
    rec.lang = lang;
    rec.continuous = true;
    rec.interimResults = true;
    rec.onresult = (e) => {
      if (over) return;
      results = e.results;
      handlers.heard(joinSegments(results, false));
    };
    rec.onerror = (e) => (problem = e.error in PROBLEM ? PROBLEM[e.error] : 'failed');
    rec.onend = end;
    try {
      rec.start();
    } catch {
      problem = 'failed';
      queueMicrotask(end);
    }
    return {
      stop: () => rec.stop(),
      cancel: () => {
        over = true;
        rec.abort();
      },
    };
  }
}
