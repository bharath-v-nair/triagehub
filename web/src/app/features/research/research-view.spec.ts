import {
  fileSize,
  lastFullDay,
  type DataQuality,
  type DataQuery,
  answerText,
  answersFor,
  checkLabel,
  doubtful,
  matrix,
  suggestedQuestion,
  toApiValue,
  valueInput,
  weekLabel,
  paperName,
  visitTime,
} from './research-view';

const S1 = '00000000-0000-0000-0000-000000000001';
const S2 = '00000000-0000-0000-0000-000000000002';

const quality: DataQuality = {
  refreshedAt: null,
  sites: [
    { siteId: S1, code: 'S01' },
    { siteId: S2, code: 'S02' },
  ],
  checks: [
    { code: 'late_entry', kind: 'late', field: 'received_at' },
    { code: 'spo2_missing', kind: 'missing', field: 'spo2' },
  ],
  totals: [
    { siteId: S1, weekStart: '2026-08-03', visits: 10, triaged: 9 },
    { siteId: S1, weekStart: '2026-08-10', visits: 20, triaged: 20 },
    { siteId: S2, weekStart: '2026-08-03', visits: 5, triaged: 5 },
  ],
  counts: [
    { check: 'late_entry', siteId: S1, weekStart: '2026-08-03', count: 2 },
    { check: 'late_entry', siteId: S1, weekStart: '2026-08-10', count: 3 },
    { check: 'late_entry', siteId: S2, weekStart: '2026-08-03', count: 1 },
  ],
};

/** Every check of the server's catalogue (Checks.cs). */
const CODES = [
  'temperature_missing',
  'respiratory_rate_missing',
  'spo2_missing',
  'heart_rate_missing',
  'systolic_bp_missing',
  'phone_reason_missing',
  'override_reason_missing',
  'arrival_time_missing',
  'triage_time_missing',
  'paper_entries_differ',
  'temperature_impossible',
  'respiratory_rate_impossible',
  'spo2_impossible',
  'heart_rate_impossible',
  'systolic_bp_impossible',
  'triage_before_arrival',
  'late_entry',
  'duplicate_registration',
];

describe('the checks by site', () => {
  const late = (week: string | null) =>
    matrix(quality, week).groups.find((g) => g.kind === 'late')!.rows[0];

  it('adds the weeks up, or shows one of them', () => {
    expect(late(null)).toMatchObject({ cells: [5, 1], total: 6 });
    expect(late('2026-08-10')).toMatchObject({ cells: [3, 0], total: 3 });
    expect(matrix(quality, null)).toMatchObject({
      visits: [30, 5],
      totalVisits: 35,
      maxShare: 0.2,
    });
    expect(matrix(quality, '2026-08-03').visits).toEqual([10, 5]);
  });

  it('keeps a check that found nothing, as zeros', () => {
    const missing = matrix(quality, null).groups.find((g) => g.kind === 'missing')!;
    expect(missing.rows[0]).toMatchObject({ check: 'spo2_missing', cells: [0, 0], total: 0 });
  });
});

describe('words', () => {
  it.each(CODES)('%s has a name, a question that fits, and answers', (code) => {
    expect(checkLabel(code)).not.toBe(code);
    expect(suggestedQuestion(code).length).toBeGreaterThan(10);
    expect(suggestedQuestion(code).length).toBeLessThanOrEqual(300);
    expect(answersFor(code).length).toBeGreaterThan(code === 'paper_entries_differ' ? 0 : 1);
  });

  it('leads the desk to a paper form by its number and day, also without a time', () => {
    expect(paperName({ token: '062', formNo: null })).toBe('062');
    expect(paperName({ token: null, formNo: 'B-7' })).toBe('Form B-7');
    expect(paperName({ token: null, formNo: null })).toBe('–');
    expect(visitTime({ day: '2026-08-03', arrivedAt: null })).toBe('3 Aug 2026, no time');
    expect(visitTime({ day: '2026-08-03', arrivedAt: '2026-08-03T04:30:00Z' })).toBe(
      '3 Aug, 10:00',
    );
    expect(visitTime({ day: null, arrivedAt: null })).toBe('');
  });

  it('asks to settle two paper entries, not to give a value', () => {
    expect(answersFor('paper_entries_differ').map((a) => a.answer)).toEqual(['confirmed']);
    expect(doubtful('paper_entries_differ', 'paper_form', null)).toBe('Not settled');
  });

  it('says what is doubtful', () => {
    expect(doubtful('spo2_impossible', 'spo2', '970')).toBe('970 %');
    expect(doubtful('spo2_missing', 'spo2', null)).toBe('Missing');
    expect(doubtful('late_entry', 'received_at', '135 min')).toBe('135 min late');
    expect(doubtful('duplicate_registration', 'arrived_at', null)).toBe('Second registration');
  });

  it('reads an answer back in words, a time in Indian time', () => {
    const q = (patch: Partial<DataQuery>) => ({ check: 'late_entry', ...patch }) as DataQuery;
    expect(answerText(q({ field: 'spo2', answer: 'corrected', newValue: '97' }))).toBe('97 %');
    expect(
      answerText(q({ field: 'phone_reason', answer: 'corrected', newValue: 'unconscious' })),
    ).toBe('Patient unconscious');
    expect(
      answerText(
        q({ field: 'received_at', answer: 'corrected', newValue: '2026-10-01T04:35:00+00:00' }),
      ),
    ).toBe('Triaged 1 Oct, 10:05');
    expect(answerText(q({ field: 'received_at', answer: 'confirmed' }))).toBe(
      'The triage time is right',
    );
    expect(
      answerText(
        q({
          check: 'arrival_time_missing',
          field: 'arrived_at',
          answer: 'corrected',
          newValue: '2026-08-03T04:20:00Z',
        }),
      ),
    ).toBe('Arrived 3 Aug, 09:50');
    expect(weekLabel('2026-08-03')).toBe('Week of 3 Aug');
  });

  it('sends a typed time as Indian time and leaves a number alone', () => {
    expect(toApiValue('received_at', '2026-10-01T10:05')).toBe('2026-10-01T10:05:00+05:30');
    expect(toApiValue('spo2', ' 97 ')).toBe('97');
    expect(valueInput('override_reason').kind).toBe('code');
  });

  it('never offers "right as it is" for a value that cannot be true or is not there', () => {
    for (const code of CODES.filter((c) => /_(missing|impossible)$/.test(c)))
      expect(answersFor(code).map((a) => a.answer)).toEqual(['corrected', 'not_available']);
  });
});

describe('a freeze', () => {
  it('may include the day before the refresh, by the Indian calendar', () => {
    // 23:59 and 00:01 on the clock in India.
    expect(lastFullDay('2026-10-21T18:29:00Z')).toBe('2026-10-20');
    expect(lastFullDay('2026-10-21T18:31:00Z')).toBe('2026-10-21');
    expect(lastFullDay(null)).toBe('');
  });

  it('shows a size a person can read', () => {
    expect([fileSize(812), fileSize(2_113_900)]).toEqual(['1 KB', '2.1 MB']);
  });
});
