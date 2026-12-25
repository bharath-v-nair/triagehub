import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { Schemas } from '../../core/api/api';
import { ProtocolAsk } from './protocol-ask';

type Reply = Schemas['ProtocolReply'];

const base: Reply = {
  questionId: '0193f0a0-0000-7000-8000-000000000001',
  outcome: 'answered',
  answer: 'Every 30 minutes.',
  citations: [
    {
      chunkId: 'sop01:intervals-by-zone',
      document: 'SAMPLE SOP 01 Re-triage',
      section: 'Intervals by zone',
      sample: true,
      quote: 'Re-triage Yellow patients every 30 minutes.',
    },
  ],
  message: null,
  refusal: null,
  cacheHit: false,
  corpusVersion: '2026-10-01',
};

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(ProtocolAsk);
  const http = TestBed.inject(HttpTestingController);
  const el = fixture.nativeElement as HTMLElement;
  const text = (selector: string) =>
    el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
  const open = () => {
    el.querySelector<HTMLButtonElement>('[data-ask-open]')!.click();
    fixture.detectChanges();
  };
  const ask = async (question: string) => {
    const box = el.querySelector<HTMLTextAreaElement>('textarea')!;
    box.value = question;
    box.dispatchEvent(new Event('input'));
    el.querySelector<HTMLFormElement>('form')!.dispatchEvent(new Event('submit'));
    fixture.detectChanges();
  };
  const settle = async () => {
    await fixture.whenStable();
    fixture.detectChanges();
  };
  fixture.detectChanges();
  return { fixture, http, el, text, open, ask, settle };
}

describe('ProtocolAsk', () => {
  it('is a button beside the form; the dialog opens only when asked', () => {
    const { el, open } = setup();
    expect(el.querySelector('[role="dialog"]')).toBeNull();
    expect(el.querySelector('[data-ask-open]')!.textContent).toContain('Ask the protocol');
    open();
    expect(el.querySelector('[role="dialog"]')).not.toBeNull();
  });

  it('closes and gives focus back to the button that opened it', () => {
    const { fixture, el, open } = setup();
    const opener = el.querySelector<HTMLButtonElement>('[data-ask-open]')!;
    document.body.appendChild(el);
    opener.focus();
    open();
    el.querySelector<HTMLButtonElement>('[aria-label="Close"]')!.click();
    fixture.detectChanges();
    expect(el.querySelector('[role="dialog"]')).toBeNull();
    expect(document.activeElement).toBe(opener);
    el.remove();
  });

  it('says in words, not only colour, when a question is too long', async () => {
    const { fixture, text, open, ask } = setup();
    open();
    await ask('x'.repeat(301));
    fixture.detectChanges();
    expect(text('#pa-count')).toContain('Shorten to 300 characters');
  });

  it('posts the question and shows the verified quote and its source before the answer', async () => {
    const { http, el, text, open, ask, settle } = setup();
    open();
    await ask('How often do I re-triage Yellow?');
    const req = http.expectOne('/api/v1/ai/protocol/ask');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ question: 'How often do I re-triage Yellow?' });
    req.flush(base);
    await settle();

    const quote = el.querySelector('blockquote')!;
    const answer = el.querySelector('[data-answer]')!;
    expect(quote.textContent).toContain('Re-triage Yellow patients every 30 minutes.');
    expect(quote.compareDocumentPosition(answer) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(text('[data-source]')).toBe('SAMPLE SOP 01 Re-triage › Intervals by zone');
    expect(text('[data-sample]')).toBe('Sample procedure, not a hospital document');
    expect(text('[data-answer]')).toBe('Every 30 minutes.');
    http.verify();
  });

  it('shows markup in an answer or a quote as plain text', async () => {
    const { http, el, open, ask, settle } = setup();
    open();
    await ask('How often do I re-triage Yellow?');
    const markup = '<img src=x onerror=alert(1)><b>now</b>';
    http.expectOne('/api/v1/ai/protocol/ask').flush({
      ...base,
      answer: markup,
      citations: [{ ...base.citations[0], quote: markup }],
    });
    await settle();
    expect(el.querySelector('[data-answer]')!.textContent).toContain(markup);
    expect(el.querySelector('blockquote')!.textContent).toContain(markup);
    expect(el.querySelector('[role="dialog"] img, [role="dialog"] b')).toBeNull();
  });

  it.each([
    ['refused', 'This is a treatment question. Ask the duty medical officer.', 'info'],
    ['unavailable', 'Protocol help is unavailable. Use the printed chart.', 'warning'],
    [
      'no_verified_answer',
      'No verified answer. Check the printed chart or ask the nurse in charge.',
      'warning',
    ],
  ] as const)('shows the server’s own words for %s', async (outcome, message, tone) => {
    const { http, el, text, open, ask, settle } = setup();
    open();
    await ask('What dose of paracetamol?');
    http
      .expectOne('/api/v1/ai/protocol/ask')
      .flush({ ...base, outcome, answer: null, citations: [], message });
    await settle();
    expect(text('[data-message]')).toBe(message);
    expect(el.querySelector('[data-message]')!.getAttribute('data-tone')).toBe(tone);
    expect(el.querySelector('blockquote')).toBeNull();
  });

  it('says help is unavailable when the server cannot be reached, never an error page', async () => {
    const { http, text, open, ask, settle } = setup();
    open();
    await ask('How often do I re-triage Yellow?');
    http.expectOne('/api/v1/ai/protocol/ask').error(new ProgressEvent('error'), { status: 0 });
    await settle();
    expect(text('[data-message]')).toBe('Protocol help is unavailable. Use the printed chart.');
  });

  it('shows a refusal as the server wrote it, naming who to ask, with no quote or answer', async () => {
    const { http, el, text, open, ask, settle } = setup();
    open();
    await ask('What dose of paracetamol for a child?');
    http.expectOne('/api/v1/ai/protocol/ask').flush({
      ...base,
      outcome: 'refused',
      answer: null,
      citations: [],
      refusal: 'treatment',
      message: 'This is a treatment question. Ask the duty medical officer.',
    });
    await settle();
    expect(text('[data-message]')).toBe(
      'This is a treatment question. Ask the duty medical officer.',
    );
    expect(el.querySelector('[data-answer]')).toBeNull();
    expect(el.querySelector('blockquote')).toBeNull();
  });

  it('turns a server fault into the unavailable sentence, never an error page', async () => {
    const { http, text, open, ask, settle } = setup();
    open();
    await ask('How often do I re-triage Yellow?');
    http
      .expectOne('/api/v1/ai/protocol/ask')
      .flush({ title: 'boom' }, { status: 500, statusText: 'Server Error' });
    await settle();
    expect(text('[data-message]')).toBe('Protocol help is unavailable. Use the printed chart.');
  });

  it("shows the server's own words for a question it will not take", async () => {
    const { http, text, open, ask, settle } = setup();
    open();
    await ask('How often do I re-triage Yellow?');
    http
      .expectOne('/api/v1/ai/protocol/ask')
      .flush(
        { code: 'invalid_question', title: 'Type a question of up to 300 characters.' },
        { status: 400, statusText: 'Bad Request' },
      );
    await settle();
    expect(text('[data-message]')).toBe('Type a question of up to 300 characters.');
  });

  it('does not send an empty or over-long question', async () => {
    const { http, el, open, ask } = setup();
    open();
    await ask('   ');
    await ask('x'.repeat(301));
    http.expectNone('/api/v1/ai/protocol/ask');
    expect(el.querySelector<HTMLButtonElement>('[data-ask-send]')!.disabled).toBe(true);
  });
});
