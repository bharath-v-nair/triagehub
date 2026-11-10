import ruleSetV1 from '../../../../rules/v1/rule-set.json';
import ruleSetV2 from '../../../../rules/v2/rule-set.json';
import { LabelPipe } from './label.pipe';
import { ANSWERS, LABELS, answer, label, labels } from './labels';

describe('label', () => {
  it('gives the clinician wording for codes the screens print', () => {
    expect(label('heat_stroke')).toBe('Heat stroke');
    expect(label('fever_with_headache_chest_pain_jaundice')).toBe(
      'Fever with headache / chest pain / jaundice',
    );
    expect(label('flail_chest_paradoxical_respiration')).toBe(
      'Flail chest / paradoxical respiration',
    );
    expect(label('spo2_less_than_95_percent')).toBe('SpO₂ <95%');
  });

  it('gives the answer to a choice question only for that question', () => {
    expect(answer('pregnancy', 'not_applicable')).toBe('Not applicable');
    expect(answer('sex', 'male')).toBe('Male');
    expect(answer('avpu', 'pain')).toBe('Responds to pain');
    expect(answer('airway', 'patent')).toBe('Patent');
    expect(answer('avpu', 'new_answer')).toBe('New answer');
    expect(answer('sex', null)).toBe('');
    // Free text is not an answer: "pain" typed as a complaint stays pain.
    expect(label('pain')).toBe('Pain');
    expect(label('voice')).toBe('Voice');
  });

  it('has words for every rule and every enumerated answer in both rule versions', () => {
    for (const rs of [ruleSetV1, ruleSetV2] as {
      rules: { id: string }[];
      inputs: Record<string, unknown>;
    }[]) {
      for (const r of rs.rules) expect(LABELS[r.id], r.id).toBeTruthy();
      for (const [key, v] of Object.entries(rs.inputs)) {
        const values = Array.isArray(v) ? v : ((v as { values?: string[] }).values ?? []);
        for (const code of values) expect(ANSWERS[key]?.[code], `${key}: ${code}`).toBeTruthy();
      }
    }
  });

  it('never shows a label with an underscore', () => {
    for (const [code, words] of Object.entries(LABELS)) expect(words, code).not.toContain('_');
    for (const map of Object.values(ANSWERS))
      for (const [code, words] of Object.entries(map)) expect(words, code).not.toContain('_');
  });

  it('turns an unknown code into readable words, never raw', () => {
    expect(label('some_new_code')).toBe('Some new code');
    expect(label('double__underscore_')).toBe('Double underscore');
    expect(label('')).toBe('');
    expect(label(null)).toBe('');
    expect(label(undefined)).toBe('');
  });

  it('keeps free text as written apart from a capital first letter', () => {
    expect(label('fever for 3 days')).toBe('Fever for 3 days');
  });

  it('joins a list in order and drops blanks', () => {
    expect(labels(['heat_stroke', null, 'some_code'])).toBe('Heat stroke · Some code');
    expect(labels(['heat_stroke', 'red_eye'], ', ')).toBe('Heat stroke, Red eye');
    expect(labels(null)).toBe('');
  });
});

describe('thLabel pipe', () => {
  const pipe = new LabelPipe();
  it('labels one code or a list', () => {
    expect(pipe.transform('heat_stroke')).toBe('Heat stroke');
    expect(pipe.transform(['heat_stroke', 'pelvic_fracture'])).toBe(
      'Heat stroke · Pelvic fracture',
    );
    expect(pipe.transform('male', 'sex')).toBe('Male');
    expect(pipe.transform(null)).toBe('');
  });
});
