// One sort, flag and wait function for every board view (ADR 0019 §2): S5 table (D), S5 columns (E)
// and the staff wall board. The Angular board service ports this file as it is.
import { html, icon } from './ui.js';
import { arrivals } from './data.js';

// Doctor-wait targets per zone, provisional (set by the trial protocol).
export const target = { red: 10, yellow: 30, green: 120 };
export const ZONES = [[null, 'Not triaged'], ['red', 'Red'], ['yellow', 'Yellow'], ['green', 'Green']];
const SHAPES = { red: 'triangle', yellow: 'circle', green: 'square' };
export const shape = (z, cls = '') => (z ? icon(SHAPES[z], `zshape-${z} ${cls}`) : html`<span class="zs-none" aria-hidden="true"></span>`);

// Fail safe: a missing zone sorts as "Not triaged" (first), never as Green.
const rank = (a) => ({ red: 1, yellow: 2, green: 3 }[a.zone] ?? 0);

// Wait state: near at 75% of the target, over past it, critical past twice it. Fail safe: when the rules
// say more urgent than the nurse's zone, the wait is measured against the more urgent zone's target.
export function waitState(a) {
  if (a.broughtDead) return { s: 'critical', n: a.waiting };
  if (a.seenBy) return { s: 'seen', n: a.seenAfter ?? a.waiting };
  const t = target[a.mismatch ?? a.zone];
  if (!t) return { s: 'none', n: a.waiting };
  const s = a.waiting > 2 * t ? 'critical' : a.waiting > t ? 'over' : a.waiting >= 0.75 * t ? 'due' : 'ok';
  return { s, t, n: a.waiting, ratio: Math.min(a.waiting / t, 1), over: a.waiting - t, against: a.mismatch };
}
export const late = (a) => ['over', 'critical'].includes(waitState(a).s);
// Anything a doctor must act on: never hidden behind "+N more".
export const hasAlert = (a) => Boolean(a.mismatch || a.broughtDead || (a.zone === 'red' && !a.seenBy) || late(a) || ['due-soon', 'overdue', 'critical'].includes(a.r?.state));

// Within a zone: rules-more-urgent first (ADR 0019 §5), then not seen by longest wait, then seen.
export function sortZone(rows) {
  return rows.slice().sort((x, y) => (y.mismatch ? 1 : 0) - (x.mismatch ? 1 : 0)
    || (x.seenBy ? 1 : 0) - (y.seenBy ? 1 : 0)
    || y.waiting - x.waiting);
}
export function groups(list = arrivals) {
  const open = list.filter((a) => !a.broughtDead);
  return ZONES.map(([z, label]) => {
    const rows = sortZone(open.filter((a) => (a.zone ?? null) === z || (z === null && rank(a) === 0)));
    return { z, label, rows, late: rows.filter(late).length, target: target[z] };
  });
}

// "Needs doctor now": brought dead / no pulse first, then rules-say-more-urgent, then Red not seen.
export function needs(list = arrivals) {
  return [
    ...list.filter((a) => a.broughtDead).map((a) => ({ a, kind: 'dead', next: 'Resuscitate or confirm death', why: a.unknown ? 'Flagged at the desk · unknown patient · ambulance' : 'Flagged at the desk · ambulance' })),
    ...list.filter((a) => a.mismatch).map((a) => ({ a, kind: 'mismatch', next: 'Review the zone', why: `${a.complaint} · SBP 86` })),
    ...sortZone(list.filter((a) => a.zone === 'red' && !a.seenBy)).map((a) => ({ a, kind: 'red', next: 'See now', why: a.complaint })),
  ];
}

// ---------- shared cells ----------
export const zoneChip = (z, label) => (z
  ? html`<span class="zone-badge sm" data-zone="${z}">${icon(SHAPES[z])}${label ?? { red: 'Red', yellow: 'Yellow', green: 'Green' }[z]}</span>`
  : html`<span class="zone-badge sm" data-zone="none">${label ?? 'Not triaged'}</span>`);
// Until a doctor decides, never "dead": the patient may be salvageable (ADR 0019 §12, design review).
export const deadMarker = (text = 'No signs of life · doctor now') => html`<span class="dead-marker">${icon('cross', 'w-3 h-3')}${text}</span>`;
export const mismatch = (a) => html`<span class="mismatch"><span class="mismatch-k">Nurse chose</span>${zoneChip(a.zone)}<span class="mismatch-k">Rules say</span>${zoneChip(a.mismatch)}</span>`;

export function waitCell(a, { bar = true, note: withNote = true } = {}) {
  const w = waitState(a);
  if (a.broughtDead) return html`<div class="wait" data-s="critical"><span class="wait-n">${a.waiting}<small>min</small></span><span class="wait-note">since arrival</span></div>`;
  if (w.s === 'seen') return html`<div class="wait" data-s="seen"><span class="wait-note">Seen after ${w.n} min</span></div>`;
  const b = bar && w.t ? html`<span class="wait-bar" aria-hidden="true"><i style="width:${Math.round(w.ratio * 100)}%"></i></span>` : '';
  const tz = w.against ? ` ${w.against === 'red' ? 'Red' : 'Yellow'}` : '';
  const note = w.s === 'critical' ? `critical · ${w.over} min over${tz} target`
    : w.s === 'over' ? `${w.over} min over${tz} target`
      : a.zoneSince ? `Red since ${a.zoneSince}` : '';
  return html`<div class="wait" data-s="${w.s}"><span class="wait-n">${w.n}<small>min</small></span>${b}${note && withNote ? html`<span class="wait-note">${note}</span>` : ''}</div>`;
}

// Re-triage and status only when they need action (ADR 0019 §2, §7).
export function statusCell(a) {
  const r = a.r ?? {};
  const t = a.zone ? 're-triage' : 'triage'; // not triaged yet: the first triage is due
  const rt = { 'due-soon': `${t} in ${r.min} min`, overdue: `${t} overdue ${r.min} min`, critical: `critical · ${t} overdue ${r.min} min` }[r.state];
  const stage = ['Waiting doctor', 'Waiting triage', 'With doctor'].includes(a.stage) || a.broughtDead ? '' : a.stage;
  return html`<span class="inline-flex items-center gap-3">${rt ? html`<span class="rt" data-s="${r.state}">${icon(r.state === 'due-soon' ? 'clock' : 'alert')}${rt}</span>` : ''}${stage ? html`<span class="text-muted-foreground">${stage}</span>` : ''}</span>`;
}

const initials = (name) => name.replace(/^Dr /, '').split(' ').map((p) => p[0]).join('');
export const withCell = (a) => (a.seenBy ? html`<span class="with"><span class="av" aria-hidden="true">${initials(a.seenBy)}</span>${a.seenBy}</span>` : '');

export function flagsCell(a, { hot = true } = {}) {
  const f = [];
  if (hot && a.mismatch) f.push(html`<span class="flag flag-hot">${icon('arrowUp')}Rules: Red</span>`);
  if (a.offlineOrigin) f.push(html`<span class="flag">${icon('offline')}From offline tablet</span>`);
  if (a.unknown) f.push(html`<span class="flag">Unknown patient</span>`);
  if (a.child) f.push(html`<span class="flag">Child rules</span>`);
  return html`<span class="inline-flex items-center gap-3">${f}</span>`;
}

export function groupHead(g) {
  return html`${zoneChip(g.z, g.z ? undefined : g.label)}<span class="n">${g.rows.length}</span>${g.target ? html`<span class="target">target ${g.target} min</span>` : ''}${g.late ? html`<span class="late">${g.late} over target</span>` : ''}`;
}
