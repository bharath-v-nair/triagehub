import { amendmentBody, assessmentBody, mlcBody, timeToday, treatmentBody } from './doctor-command';

const AT = '2026-10-29T10:00:00.000Z';
const NOW = Date.parse(AT);

describe('assessmentBody (ADR 0017 §4)', () => {
  it('sends only the findings of the chosen kind, blank text as null, NAD as given', () => {
    const r = assessmentBody(
      {
        kind: 'trauma',
        findings: { a: { text: '', nad: true }, b: { text: ' RR 28 ', nad: false } },
        diagnosis: ' Rib fracture ',
        reason: '',
      },
      null,
      AT,
    );
    expect(r.errors).toEqual([]);
    expect(Object.keys(r.body!.findings)).toEqual(['a', 'b', 'c', 'd', 'e']);
    expect(r.body!.findings.a).toEqual({ text: null, nad: true });
    expect(r.body!.findings.b).toEqual({ text: 'RR 28', nad: false });
    expect(r.body!.provisionalDiagnosis).toBe('Rib fracture');
    expect(r.body!.supersedesId).toBeNull();
  });

  it('a correction names the assessment it supersedes and needs a reason', () => {
    const draft = { kind: 'medical' as const, findings: {}, diagnosis: 'AGE', reason: '' };
    expect(assessmentBody(draft, 'old-id', AT).errors).toEqual(['reason']);
    const r = assessmentBody({ ...draft, reason: 'wrong side' }, 'old-id', AT);
    expect(r.body).toMatchObject({ supersedesId: 'old-id', amendReason: 'wrong side' });
  });
});

describe('treatment entries', () => {
  it('need what was given; the time defaults to now', () => {
    expect(
      treatmentBody({ what: ' ', doseRoute: '', time: '', reason: '' }, 's', NOW).errors,
    ).toEqual(['what']);
    const r = treatmentBody(
      { what: 'O2', doseRoute: '4 L/min mask', time: '', reason: '' },
      's',
      NOW,
    );
    expect(r.body).toEqual({ what: 'O2', doseRoute: '4 L/min mask', givenAt: AT, givenBy: 's' });
  });

  it('take the time typed, on this workstation’s date', () => {
    const iso = timeToday('09:15', NOW);
    const d = new Date(iso);
    expect([d.getHours(), d.getMinutes()]).toEqual([9, 15]);
    expect(timeToday('25:99', NOW)).toBe(AT);
  });

  it('a time later than now is last night, not tomorrow', () => {
    const justAfterMidnight = new Date(NOW);
    justAfterMidnight.setHours(0, 10, 0, 0);
    const d = new Date(timeToday('23:50', justAfterMidnight.getTime()));
    expect(justAfterMidnight.getTime() - d.getTime()).toBe(20 * 60_000);
  });

  it('an amendment needs a reason', () => {
    const d = { what: 'NS 500 ml', doseRoute: 'IV', time: '', reason: '' };
    expect(amendmentBody(d, 's', NOW).errors).toEqual(['reason']);
    expect(amendmentBody({ ...d, reason: 'dose typo' }, 's', NOW).body).toMatchObject({
      what: 'NS 500 ml',
      reason: 'dose typo',
    });
  });
});

describe('mlcBody', () => {
  it('clearing needs a note; confirming does not', () => {
    expect(mlcBody('cleared', ' ', AT).errors).toEqual(['note']);
    expect(mlcBody('confirmed', '', AT).body).toEqual({ action: 'confirmed', at: AT, note: null });
  });
});
