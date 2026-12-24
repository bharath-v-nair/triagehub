import type { Schemas } from '../../core/api/api';
import { type Evaluation, evaluateAll } from '../triage/rule-evaluator';

export type VersionList = Schemas['RuleVersionList'];
export type Version = Schemas['RuleVersionDetail'];
export type Rule = Schemas['WorkbenchRule'];
export type Limit = Rule['limits'][number];
export type GoldenCase = Schemas['GoldenCase'];

const INPUT: Record<string, string> = {
  respiratoryRate: 'Respiratory rate',
  heartRate: 'Pulse rate',
  systolicBp: 'Systolic BP',
  diastolicBp: 'Diastolic BP',
  spo2: 'SpO2',
  gcs: 'GCS',
  burnBsaPercent: 'Burn area %',
  singleBreathCount: 'Single breath count',
  fallHeightMultiple: 'Fall, times own height',
  fallStairs: 'Fall, stairs',
  grbsMgDl: 'GRBS mg/dL',
  ageYears: 'Age in years',
  fetalHeartRate: 'Fetal heart rate',
};
const OPERATOR: Record<string, string> = {
  '<': 'below',
  '<=': 'at or below',
  '>': 'above',
  '>=': 'at or above',
  '===': 'exactly',
  '!==': 'not',
};

/** "SpO2 below": the words in front of a limit's number. */
export const limitName = (l: Limit): string =>
  `${INPUT[l.input] ?? l.input} ${OPERATOR[l.operator] ?? l.operator}`;

export interface RuleChange {
  id: string;
  label: string;
  /** Each fact that differs, in words. */
  facts: { name: string; from: string; to: string }[];
  zone: { from: Rule['zone']; to: Rule['zone'] } | null;
  reason: string | null;
}

/** What differs between two versions, rule by rule. A rule one side lacks is added or removed. */
export function compare(before: Version, after: Version): RuleChange[] {
  const old = new Map(before.rules.map((r) => [r.id, r]));
  const now = new Map(after.rules.map((r) => [r.id, r]));
  const changes: RuleChange[] = [];
  for (const id of new Set([...now.keys(), ...old.keys()])) {
    const [a, b] = [old.get(id), now.get(id)];
    if (!a || !b) {
      const word = b ? ['not there', 'added'] : ['there', 'removed'];
      const facts = [{ name: 'Rule', from: word[0], to: word[1] }];
      changes.push({ id, label: (b ?? a)!.label, facts, zone: null, reason: b?.reason ?? null });
      continue;
    }
    const facts: RuleChange['facts'] = [];
    // A rule whose limits are other limits changed its logic, which a workbench edit never does: say so, compare no numbers.
    const shape = (r: Rule) => r.limits.map(limitName).join();
    if (shape(a) !== shape(b))
      facts.push({
        name: 'Limits',
        from: `${a.limits.length} limits`,
        to: `${b.limits.length} limits, other logic`,
      });
    else
      a.limits.forEach((l, i) => {
        if (l.value !== b.limits[i].value)
          facts.push({ name: limitName(l), from: `${l.value}`, to: `${b.limits[i].value}` });
      });
    if (a.label !== b.label) facts.push({ name: 'Label', from: a.label, to: b.label });
    const zone = a.zone === b.zone ? null : { from: a.zone, to: b.zone };
    if (facts.length || zone)
      changes.push({ id, label: b.label, facts, zone, reason: b.reason ?? null });
  }
  return changes;
}

type Zone = Evaluation['suggestion'];
/** "Incomplete" leaves the zone to the nurse, so it stands above Green and below Yellow. */
const URGENCY: Record<Zone, number> = { green: 0, incomplete: 1, yellow: 2, red: 3 };
export const lessUrgent = (from: Zone, to: Zone): boolean => URGENCY[to] < URGENCY[from];

export interface CaseResult {
  id: string;
  title: string;
  expected: Zone;
  got: Zone;
  /** Rules that fire and were not expected, and the other way round. */
  added: string[];
  gone: string[];
  lowered: boolean;
}

/** Runs every golden case in this browser and returns the ones that do not give the expected result, lowered ones first. */
export function failures(version: Version): CaseResult[] {
  const results = evaluateAll(
    version.definition,
    version.cases.map((c) => c.inputs),
  );
  return version.cases
    .map((c, i) => {
      const got = results[i];
      const pairs = [
        [c.firedRules, got.firedRules],
        [c.screenItems, got.screenItems],
        [c.alerts, got.alerts],
      ] as const;
      return {
        id: c.id,
        title: c.title,
        expected: c.suggestion,
        got: got.suggestion,
        added: pairs.flatMap(([e, g]) => (e ? g.filter((r) => !e.includes(r)) : [])),
        gone: pairs.flatMap(([e, g]) => (e ? e.filter((r) => !g.includes(r)) : [])),
        lowered: lessUrgent(c.suggestion, got.suggestion),
      };
    })
    .filter((r) => r.expected !== r.got || r.added.length || r.gone.length)
    .sort((a, b) => Number(b.lowered) - Number(a.lowered));
}

export interface Accepted {
  id: string;
  title: string;
  was: Zone;
  now: Zone;
  reason: string;
  lowered: boolean;
}

/** Golden cases whose expected result this version changed on purpose: what a signer must read. */
export function accepted(before: Version, after: Version): Accepted[] {
  const old = new Map(before.cases.map((c) => [c.id, c]));
  const facts = (c: GoldenCase) =>
    JSON.stringify([c.suggestion, c.firedRules, c.screenItems, c.alerts]);
  return after.cases
    .filter((c) => c.reason && old.has(c.id) && facts(old.get(c.id)!) !== facts(c))
    .map((c) => {
      const was = old.get(c.id)!.suggestion;
      return {
        id: c.id,
        title: c.title,
        was,
        now: c.suggestion,
        reason: c.reason!,
        lowered: lessUrgent(was, c.suggestion),
      };
    })
    .sort((a, b) => Number(b.lowered) - Number(a.lowered));
}

export const count = (n: number, one: string): string => `${n} ${one}${n === 1 ? '' : 's'}`;
