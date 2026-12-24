import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { Schemas } from '../../core/api/api';
import { DataScreen } from './data-screen';

type Draft = Schemas['DataDraft'];
type Run = Schemas['DataRun'];

const ASK = '/api/v1/ai/data/ask';
const RUN = '/api/v1/ai/data/run';

const draft: Draft = {
  draftId: '0193f0a0-0000-7000-8000-000000000001',
  outcome: 'drafted',
  sql: 'select zone, count(*) as patients from analytics.visit group by zone',
  explanation: 'Counts patients in each zone.',
  message: null,
};
const ran: Run = {
  outcome: 'ran',
  columns: ['zone', 'patients'],
  rows: [
    ['red', 41],
    ['yellow', 90],
  ],
  ordered: false,
  more: false,
  hiddenCells: 0,
  hiddenRows: 1,
  message: null,
};

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(DataScreen);
  const http = TestBed.inject(HttpTestingController);
  const el = fixture.nativeElement as HTMLElement;
  const text = (selector: string) =>
    el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
  const click = (selector: string) => {
    el.querySelector<HTMLElement>(selector)!.click();
    fixture.detectChanges();
  };
  const ask = (question: string) => {
    const box = el.querySelector<HTMLTextAreaElement>('textarea')!;
    box.value = question;
    box.dispatchEvent(new Event('input'));
    el.querySelector<HTMLFormElement>('[data-ask-form]')!.dispatchEvent(new Event('submit'));
    fixture.detectChanges();
  };
  const settle = async () => {
    // A task, not a microtask: the reply passes through more than one promise before the screen changes.
    await new Promise((done) => setTimeout(done));
    await fixture.whenStable();
    fixture.detectChanges();
  };
  const drafted = async (d: Partial<Draft> = {}) => {
    ask('How many patients in each zone?');
    http.expectOne(ASK).flush({ ...draft, ...d });
    await settle();
  };
  fixture.detectChanges();
  return { http, el, text, click, ask, settle, drafted };
}

describe('DataScreen', () => {
  it('labels the data as a simulated pilot from the start', () =>
    expect(setup().text('[data-source]')).toBe('Simulated pilot data'));

  it('an example goes into the box, and nothing is sent until the person asks', () => {
    const { http, el, click } = setup();
    click('[data-example]');
    const box = el.querySelector<HTMLTextAreaElement>('textarea')!;
    expect(box.value).toBe(el.querySelector('[data-example]')!.textContent!.trim());
    http.expectNone(ASK);
  });

  it('a server without the pilot data says so and offers nothing to type or run', async () => {
    const { http, el, text, settle } = setup();
    const message = 'Pilot data is not available on this server.';
    http.expectOne('/api/v1/ai/data/status').flush({ available: false, message });
    await settle();
    expect(text('[data-not-available]')).toBe(message);
    expect(el.querySelector('form')).toBeNull();
  });

  it('no answer about the status leaves the forms up', async () => {
    const { http, el, settle } = setup();
    http.expectOne('/api/v1/ai/data/status').error(new ProgressEvent('error'));
    await settle();
    expect(el.querySelectorAll('form')).toHaveLength(2);
  });

  it('shows the SQL and its explanation, and runs nothing before the person approves it', async () => {
    const { http, el, text, drafted } = setup();
    await drafted();
    expect(text('[data-asked]')).toBe('How many patients in each zone?');
    expect(text('[data-sql]')).toBe(draft.sql);
    expect(text('[data-explanation]')).toBe(draft.explanation);
    expect(text('[data-run]')).toBe('Run this query');
    expect(text('[data-run-state]')).toBe('Not run yet.');
    expect(el.querySelector('[data-result]')).toBeNull();
    http.expectNone(RUN);
  });

  it('runs the stored draft by its id only, then shows the table and what is hidden', async () => {
    const { http, el, text, click, settle, drafted } = setup();
    await drafted();
    click('[data-run]');
    const req = http.expectOne(RUN);
    expect(req.request.body).toEqual({ draftId: draft.draftId });
    req.flush(ran);
    await settle();
    expect([...el.querySelectorAll('[data-result] th')].map((t) => t.textContent!.trim())).toEqual([
      'zone',
      'patients',
    ]);
    expect(el.querySelectorAll('[data-result] tbody tr')).toHaveLength(2);
    expect(text('[data-notes]')).toContain('1 group is left out');
    expect(text('[data-notes]')).toContain('Rows have no fixed order.');
    expect(text('[data-run-state]')).toBe('Has run.');
  });

  it('sends one request at a time: no second run, and no new question while a query runs', async () => {
    const { http, click, ask, drafted } = setup();
    await drafted();
    click('[data-run]');
    click('[data-run]');
    ask('Another question');
    http.expectOne(RUN);
    http.expectNone(ASK);
  });

  it('a new question takes the old query and result off the screen at once', async () => {
    const { http, el, click, ask, settle, drafted } = setup();
    await drafted();
    click('[data-run]');
    http.expectOne(RUN).flush(ran);
    await settle();
    ask('Another question');
    expect(el.querySelector('[data-sql]')).toBeNull();
    expect(el.querySelector('[data-result]')).toBeNull();
  });

  it.each([
    ['off', 'The data assistant is off at this site. The weekly report still works.'],
    ['over_budget', "The data assistant has reached today's limit. The weekly report still works."],
    ['unavailable', 'The data assistant is unavailable. The weekly report may still work.'],
    ['cannot_answer', 'The pilot data cannot answer this.'],
    ['no_safe_query', 'No safe query for this question. Ask it in other words.'],
  ] as const)(
    'ask, %s: the server says it and there is nothing to run',
    async (outcome, message) => {
      const { el, text, drafted } = setup();
      await drafted({ outcome, message, sql: null, explanation: null });
      expect(text('[data-message]')).toBe(message);
      expect(el.querySelector('[data-run]')).toBeNull();
    },
  );

  it.each([
    ['empty', 'Every group had fewer than 5 patients, so none is shown.', 'Has run.'],
    ['timeout', 'The query took longer than 5 seconds and was stopped.', 'The run failed.'],
    ['failed', 'The database could not run this query.', 'The run failed.'],
    ['off', 'The data assistant is off at this site.', 'No result came back.'],
  ] as const)(
    'run, %s: the server says it and no table is drawn',
    async (outcome, message, state) => {
      const { http, el, text, click, settle, drafted } = setup();
      await drafted();
      click('[data-run]');
      http.expectOne(RUN).flush({ ...ran, outcome, message, columns: [], rows: [] });
      await settle();
      expect(text('[data-message]')).toBe(message);
      expect(el.querySelector('table')).toBeNull();
      expect(text('[data-run-state]')).toBe(state);
      expect(text('[data-run]')).toBe('Run again');
      expect(text('[data-sql]')).toBe(draft.sql);
    },
  );

  it('a run with no answer is never called "not run": it may have reached the database', async () => {
    const { http, text, click, settle, drafted } = setup();
    await drafted();
    click('[data-run]');
    expect(text('[data-run-state]')).toBe('Running…');
    http.expectOne(RUN).error(new ProgressEvent('error'));
    await settle();
    expect(text('[data-run-state]')).toBe('No result came back.');
    expect(text('[data-message]')).toContain('The server did not answer');
  });

  it('the filled button is the next step: run what was drafted, or write again once the question changes', async () => {
    const { el, ask, drafted } = setup();
    await drafted();
    const filled = () =>
      [...el.querySelectorAll('.work .btn-primary')].map((b) => b.textContent!.trim());
    expect(filled()).toEqual(['Run this query']);
    ask('x'.repeat(301)); // too long, so it only edits the box
    expect(filled()).toEqual(['Write the query']);
  });

  it.each([
    [400, { code: 'invalid_question', title: 'Type a question.' }, 'Type a question.'],
    [403, { code: 'forbidden', title: 'A doctor or an admin asks.' }, 'A doctor or an admin asks.'],
    [403, { code: 'csrf', title: 'Missing token' }, 'Sign in again to use the pilot data.'],
    [401, { code: 'no_session' }, 'Sign in again to use the pilot data.'],
    [502, null, 'The server did not answer. Check the connection and try again.'],
  ])('HTTP %i %j is a message, never a blank screen', async (status, body, message) => {
    const { http, text, ask, settle } = setup();
    ask('How many patients?');
    http.expectOne(ASK).flush(body, { status, statusText: 'x' });
    await settle();
    expect(text('[data-message]')).toBe(message);
  });

  it('a draft the server no longer has is a message with what to do', async () => {
    const { http, text, click, settle, drafted } = setup();
    await drafted();
    click('[data-run]');
    const title = 'No query of yours with this id. Ask the question again.';
    http.expectOne(RUN).flush({ code: 'not_found', title }, { status: 404, statusText: 'x' });
    await settle();
    expect(text('[data-message]')).toBe(title);
  });

  it('a report request that fails is a message, and the button works again', async () => {
    const { http, el, text, settle } = setup();
    const form = el.querySelector<HTMLFormElement>('[data-report-form]')!;
    form.dispatchEvent(new Event('submit'));
    http
      .expectOne((r) => r.url === '/api/v1/ai/data/report')
      .flush(null, { status: 502, statusText: 'x' });
    await settle();
    expect(text('[data-report-message]')).toContain('The server did not answer');
    form.dispatchEvent(new Event('submit'));
    http.expectOne((r) => r.url === '/api/v1/ai/data/report');
  });

  it('says in words when a question is too long, and does not send it', () => {
    const { http, text, ask } = setup();
    ask('x'.repeat(301));
    expect(text('#dq-count')).toContain('Shorten to 300 characters');
    http.expectNone(ASK);
  });

  it('the weekly report needs no question, offers weeks 1 to 13 and names the week it shows', async () => {
    const { http, el, text, settle } = setup();
    const weeks = el.querySelector<HTMLSelectElement>('select')!;
    expect([...weeks.options].map((o) => o.value)).toEqual(
      Array.from({ length: 13 }, (_, i) => String(i + 1)),
    );
    weeks.value = '12';
    weeks.dispatchEvent(new Event('change'));
    el.querySelector<HTMLFormElement>('[data-report-form]')!.dispatchEvent(new Event('submit'));
    http.expectOne('/api/v1/ai/data/report?week=12').flush({
      outcome: 'ran',
      message: null,
      report: {
        fromWeek: 12,
        toWeek: 12,
        arrivals: 2843,
        coverage: 0.91,
        nightCoverage: 0.8,
        completeness: 0.94,
        medianTriageMinutes: 8,
        duplicateShare: 0.02,
        rangeWarnings: null,
        outages: 1,
      },
    });
    await settle();
    expect(text('[data-report] h3')).toBe('Week 12');
    expect(text('[data-report]')).toContain('2,843');
  });

  it('a report with no data shows the server’s sentence', async () => {
    const { http, el, text, settle } = setup();
    el.querySelector<HTMLFormElement>('[data-report-form]')!.dispatchEvent(new Event('submit'));
    http
      .expectOne((r) => r.url === '/api/v1/ai/data/report')
      .flush({ outcome: 'empty', report: null, message: 'No pilot data for this week.' });
    await settle();
    expect(text('[data-report-message]')).toBe('No pilot data for this week.');
  });
});
