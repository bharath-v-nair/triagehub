import { describe, expect, it } from 'vitest';
import { read, versions } from './support';

// ADR 0015 B2: rule v1 is the form; later versions keep every form item. One rule per R12 checkbox item, with the form's own id, wording and section.
const r12 = read('../docs/sources/go-998-triage-format.md');
const block = r12.slice(r12.indexOf('## 3. Triage Format as JSON'));
const form = JSON.parse(block.slice(block.indexOf('```json') + 7, block.indexOf('```', block.indexOf('```json') + 7)));
const items = form.sections
  .filter((s: any) => !['patient_details', 'triage_sign_off'].includes(s.id))
  .flatMap((s: any) => s.fields.map((f: any) => ({ section: s.title, ...f })));
const zoneOf = (section: string) => section.split(' ')[0].toLowerCase();

describe.each(versions.map((v) => [v.name, v] as const))('rule version %s follows the G.O. 998/2020 form', (name, { ruleSet }) => {
  it('has exactly one rule per form item, with its label, section and zone', () => {
    expect(items).toHaveLength(88);
    for (const item of items) {
      const rules = ruleSet.rules.filter((r: any) => r.id === item.id);
      expect(rules, item.id).toHaveLength(1);
      expect([rules[0].label, rules[0].section, rules[0].zone, rules[0].gapFill]).toEqual([item.label, item.section, zoneOf(item.section), false]);
    }
  });

  it('labels every other rule a provisional gap fill with a source', () => {
    const formIds = new Set(items.map((i: any) => i.id));
    for (const rule of ruleSet.rules.filter((r: any) => !formIds.has(r.id))) {
      expect(rule.gapFill, rule.id).toBe(true);
      expect(rule.id).toMatch(/^(gap|alert)_/);
      expect(rule.source).toMatch(/ADR 00(07|15|17|19)/);
    }
  });

  it('gives the Yellow and Green physiological checklists no zone effect (identical on the form)', () => {
    const physiology = ruleSet.rules.filter((r: any) => /^(YELLOW|GREEN) — A\. PHYSIOLOGICAL$/.test(r.section));
    expect(physiology).toHaveLength(12);
    expect(physiology.every((r: any) => r.effect === 'screen')).toBe(true);
    expect(ruleSet.rules.filter((r: any) => r.effect === 'screen')).toHaveLength(12);
  });

  it('is marked provisional with the re-triage minutes of ADR 0007', () => {
    expect(ruleSet.provisional).toBe(true);
    expect(ruleSet.notice).toBe(`${name} provisional: demo only, not clinically approved`);
    expect(ruleSet.retriageMinutes).toEqual({ red: 15, yellow: 15, green: 60 });
  });
});
