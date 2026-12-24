import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { PracticeCommands, differenceLines, measure, summarise } from './practice';

describe('the connection check', () => {
  it('takes the time under which 95% of the answered requests came back', () => {
    const times = Array.from({ length: 20 }, (_, i) => (i + 1) * 10);
    expect(summarise(times)).toEqual({ sent: 20, failed: 0, p95Ms: 190 });
  });

  it('counts a lost request and leaves it out of the time', () => {
    expect(summarise([10, null, 30])).toEqual({ sent: 3, failed: 1, p95Ms: 30 });
  });

  it('has no time when nothing came back', async () => {
    const seen: number[] = [];
    const down = () => Promise.reject(new Error('offline'));
    expect(await measure(down, (n) => seen.push(n), 0)).toEqual({
      sent: 20,
      failed: 20,
      p95Ms: null,
    });
    expect(seen.at(-1)).toBe(20);
  });
});

describe('what was entered differently', () => {
  const label = (id: string) => ({ headache: 'Headache', fever: 'Fever' })[id] ?? id;

  it('names the reading, what the patient has and what was entered', () => {
    expect(
      differenceLines(
        [
          { field: 'heartRate', given: '84', entered: '48' },
          { field: 'gcs', given: '15', entered: null },
          { field: 'temperatureC', given: '37.56', entered: '38.89' },
          { field: 'complaints', given: null, entered: 'headache' },
          { field: 'complaints', given: 'fever', entered: null },
        ],
        label,
      ),
    ).toEqual([
      'Pulse: the patient has 84, you entered 48',
      'GCS: the patient has 15, you left it empty',
      'Temperature: the patient has 99.6 °F (37.6 °C), you entered 102.0 °F (38.9 °C)',
      'Headache: you ticked this, the patient does not have it',
      'Fever: the patient has this, you did not tick it',
    ]);
  });

  it('says the neck answer once, though it fills two inputs', () => {
    const lines = differenceLines(
      [
        { field: 'cervicalSpine', given: 'no', entered: 'suspected' },
        { field: 'cervicalSpineInjury', given: 'false', entered: 'true' },
      ],
      label,
    );
    expect(lines).toEqual(['Neck injury: the patient has none, you entered suspected']);
  });
});

describe('PracticeCommands', () => {
  const setup = () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), PracticeCommands],
    });
    const commands = TestBed.inject(PracticeCommands);
    commands.caseId.set('chest-pain');
    return { commands, http: TestBed.inject(HttpTestingController) };
  };

  it('sends the readings and the zone to the practice endpoint, and nothing else', async () => {
    const { commands, http } = setup();
    const done = commands.send({
      kind: 'RecordTriage',
      body: { inputs: { heartRate: 96 }, confirmedZone: 'red', performedAt: 'now' },
    });
    const req = http.expectOne('/api/v1/training/practice/chest-pain');
    expect(req.request.body).toEqual({ inputs: { heartRate: 96 }, confirmedZone: 'red' });
    // Without it the server counts practice as an idle device and ends the session (ADR 0015 B5).
    expect(req.request.headers.get('X-User-Activity')).toBe('1');
    req.flush({ passed: true });
    await done;
    expect(commands.result()?.passed).toBe(true);
  });

  it('raises no possible MLC for a made-up patient', async () => {
    const { commands, http } = setup();
    await commands.send({ kind: 'RaiseMlc', body: {} });
    http.verify();
  });

  it('says that practice needs the network when the answer was not checked', async () => {
    const { commands, http } = setup();
    const done = commands.send({
      kind: 'RecordTriage',
      body: { inputs: {}, confirmedZone: 'red' },
    });
    http.expectOne('/api/v1/training/practice/chest-pain').error(new ProgressEvent('error'));
    await expect(done).rejects.toThrow('Practice needs the network');
  });

  it.each([
    [401, 'unauthenticated', 'Signed out', 'Sign in again to go on.'],
    [500, 'internal', 'Something failed', 'The server had a problem. Try again.'],
    [
      409,
      'no_rule_version',
      'No rule version is in effect at this hospital',
      'No rule version is in effect at this hospital.',
    ],
  ])(
    'says why the server refused (%i), not that the network failed',
    async (status, code, title, text) => {
      const { commands, http } = setup();
      const done = commands.send({
        kind: 'RecordTriage',
        body: { inputs: {}, confirmedZone: 'red' },
      });
      http
        .expectOne('/api/v1/training/practice/chest-pain')
        .flush({ code, title }, { status, statusText: 'x' });
      await expect(done).rejects.toThrow(`The answer was not checked. ${text}`);
    },
  );
});
