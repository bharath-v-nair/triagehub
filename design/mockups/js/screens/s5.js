// S5 Zone board (one dense AG Grid) and patient view as a side sheet. "Needs doctor now" is pinned
// above the grid. Disposition is two clicks; a death needs a separate confirm step (it sets Black
// and the first disposition stands, ADR 0015 B7/B10).
import { html, icon, zoneBadge, zoneText, timer, retriageTimer, alert, errorState, emptyState, loadingLabel, skeletonRows, statusChip } from '../ui.js';
import { shell } from '../shell.js';
import { grid, cell } from '../grid.js';
import { arrivals, staff, now } from '../data.js';

// Same rule as the re-triage list: not triaged first, then Red, Yellow, Green; longest wait first.
const order = { null: 0, red: 1, yellow: 2, green: 3 };
const open = arrivals.filter((a) => !a.broughtDead).sort((a, b) => order[a.zone] - order[b.zone] || b.waiting - a.waiting);
const count = (z) => arrivals.filter((a) => a.zone === z && !a.broughtDead).length;
const dispositions = ['Admitted', 'Discharged', 'Referred', 'LAMA', 'LWBS'];

// Wait for a doctor against a provisional target per zone (minutes; set by the trial protocol).
export const doctorTarget = { red: 10, yellow: 30, green: 120 };
function waitTimer(a) {
  if (a.seenBy) return html`<span class="timer" data-timer="on-time">${a.waiting} min · seen</span>`;
  const t = doctorTarget[a.zone];
  if (!t) return timer('on-time', `${a.waiting} min`);
  if (a.waiting > 2 * t) return timer('critical', `${a.waiting} min · target ${t}`);
  if (a.waiting > t) return timer('overdue', `${a.waiting} min · target ${t}`);
  if (a.waiting > t - 5) return timer('due-soon', `${a.waiting} min · target ${t}`);
  return timer('on-time', `${a.waiting} min`);
}

// Call to the waiting-room display (ADR 0016): Yellow and Green tokens still waiting for a doctor.
// A call stays on the display for 2 min; up to 2 re-calls; then the token is back to waiting with a
// note on this board only. The display has 2 call slots; a further call is queued and its 2 min start
// when it appears. Defaults to check with the trial team.
const callable = (a) => ['yellow', 'green'].includes(a.zone) && !a.seenBy;
const calls = {
  called: { '038': { at: '10:40', recalls: 1 }, '040': { at: '10:41', recalls: 2 }, '041': { queued: true } },
  'call-unanswered': { '038': { at: '10:41', recalls: 0 }, '040': { unanswered: true } },
};
function callCell(a) {
  if (!callable(a)) return '';
  const c = a.call;
  if (!c) return html`<button class="btn btn-outline btn-sm">${icon('tv', 'w-4 h-4')}Call ${a.token}</button>`;
  if (c.queued) {
    return html`<span class="flex items-center gap-2"><span class="timer" data-timer="on-time">${icon('clock')}Queued: display full</span><span class="text-muted-foreground">shows when a slot frees</span></span>`;
  }
  if (c.unanswered) {
    return html`<span class="flex items-center gap-2"><span class="timer" data-timer="due-soon">${icon('alert')}Please check with staff</span><button class="btn btn-outline btn-sm">Call ${a.token}</button></span>`;
  }
  const what = c.recalls ? `Re-called ${c.recalls} of 2 · ${c.at}` : `Called ${c.at}`;
  return html`<span class="flex items-center gap-2"><span class="timer" data-timer="on-time">${icon('tv')}${what}</span>${c.recalls < 2
    ? html`<button class="btn btn-outline btn-sm">Re-call ${a.token}</button>`
    : html`<span class="text-muted-foreground">Last call · ends 10:43</span>`}</span>`;
}

const needsDoctor = [
  { a: arrivals.find((x) => x.broughtDead), why: 'Brought dead, awaiting doctor: confirm or start resuscitation' },
  { a: arrivals.find((x) => x.mismatch), why: 'Rules say Red; nurse confirmed Yellow (snake bite, SBP 86)', zone: 'yellow', rules: 'red' },
  ...arrivals.filter((x) => x.zone === 'red' && !x.seenBy).map((a) => ({ a, why: `Red, not seen by a doctor · ${a.complaint}` })),
];

function flags(a) {
  const f = [];
  if (a.mismatch) f.push(html`<span class="timer" data-timer="critical">${icon('arrowUp')}Rules: Red</span>`);
  if (a.offlineOrigin) f.push(html`<span class="inline-flex items-center gap-1 text-muted-foreground">${icon('offline', 'w-4 h-4')}From offline tablet</span>`);
  if (a.unknown) f.push(html`<span class="text-muted-foreground">Unknown patient</span>`);
  if (a.child) f.push(html`<span class="text-muted-foreground">Child rules</span>`);
  return html`<span class="flex items-center gap-3">${f}</span>`;
}

function band(ctx) {
  return html`<section class="mx-4 mt-3 panel border-l-[6px] border-l-alert-critical-fill" aria-labelledby="nd-t">
    <div class="flex items-center gap-3 px-4 py-2 border-b border-border"><h2 id="nd-t" class="font-semibold flex items-center gap-2 text-alert-critical-fg">${icon('alert', 'w-5 h-5')}Needs doctor now</h2><span class="num text-muted-foreground">${needsDoctor.length - (ctx.state === 'conflict' ? 1 : 0)}</span><span class="hint ml-auto">Pinned above the board until seen</span></div>
    <ul class="divide-y divide-border">${needsDoctor.filter(({ a }) => !(ctx.state === 'conflict' && a.token === '044')).map(({ a, why, rules }) => html`<li class="grid grid-cols-[8.5rem_4rem_minmax(0,14rem)_minmax(0,1fr)_13rem_auto] gap-4 items-center px-4 py-1.5">
      <span>${a.broughtDead ? html`<span class="zone-badge" data-zone="none">No zone</span>` : rules ? html`<span class="flex gap-1">${zoneBadge(a.zone)}${icon('chevron', 'w-4 h-4 self-center')}${zoneBadge('red')}</span>` : zoneBadge(a.zone)}</span>
      <span class="font-bold num text-base">${a.token}</span>
      <span class="truncate"><span class="font-semibold">${a.name}</span> <span class="text-muted-foreground">${a.sex} ${a.age}</span></span>
      <span class="truncate">${why}</span>
      <span>${a.broughtDead ? timer('critical', `${a.waiting} min since arrival`) : waitTimer(a)}</span>
      <button class="btn btn-outline btn-sm">Open ${a.token}</button></li>`)}</ul>
  </section>`;
}

function filters(ctx, { stale = false } = {}) {
  const n = (v) => (stale ? '–' : v);
  const b = (label, v, pressed = false) => html`<button class="btn btn-outline btn-sm" aria-pressed="${pressed}">${label}<span class="num text-muted-foreground font-normal">${n(v)}</span></button>`;
  return html`<div class="flex items-center gap-2 px-4 py-2 bg-card border-b border-border flex-wrap">
    <div class="flex items-center gap-2" role="group" aria-label="Show zones">
      ${b('All', arrivals.length, true)}${b('Not triaged', count(null))}
      ${b(zoneText('red'), count('red'))}${b(zoneText('yellow'), count('yellow'))}${b(zoneText('green'), count('green'))}
    </div>
    <div class="ml-auto flex items-center gap-3"><span class="hint">Not triaged first, then by zone and longest wait. Doctor-wait targets provisional: Red ${doctorTarget.red}, Yellow ${doctorTarget.yellow}, Green ${doctorTarget.green} min. Call shows a Yellow or Green token on the waiting-room display for 2 min.</span>
      <label class="sr-only" for="find">Find token or name</label>
      <div class="relative"><span class="absolute left-2.5 top-1/2 -translate-y-1/2 text-muted-foreground">${icon('search', 'w-4 h-4')}</span><input id="find" class="input pl-8 w-56" placeholder="Find token or name"></div></div>
  </div>`;
}

function history(a) {
  const rows = a.token === '044'
    ? [{ t: '10:23', z: 'red', by: 'Asha R', what: 'SpO2 <95% · measured 89; RR 28' }, { t: '10:16', z: 'yellow', by: 'Biju M', what: 'Fever with Headache/chest-pain/Jaundice' }]
    : a.broughtDead ? [] : [{ t: a.last, z: a.zone, by: 'Asha R', what: a.fired }];
  return html`<section aria-labelledby="hist"><h3 id="hist" class="font-semibold">Triages</h3>
    ${rows.length ? html`<ol class="mt-2 space-y-2">${rows.map((h) => html`<li class="panel p-3 flex gap-3 items-start"><time class="num text-muted-foreground w-12">${h.t}</time>${zoneBadge(h.z)}<div><p>${h.what}</p><p class="text-sm text-muted-foreground">${h.by} · rules v1 provisional</p></div></li>`)}</ol>`
    : html`<p class="mt-1 text-muted-foreground">No triage. Flagged by the desk at ${a.arrived}: brought in by ambulance, no signs of life.</p>`}</section>`;
}

function dispositionSection(a, { chosen, conflict }) {
  if (a.broughtDead) {
    return html`<section aria-labelledby="disp" class="space-y-3"><h3 id="disp" class="font-semibold">Doctor's decision</h3>
      <div class="flex flex-wrap gap-3"><button class="btn btn-primary btn-lg">Alive: send to Red area and triage</button>
      <button class="btn btn-outline btn-lg border-alert-critical-fill text-alert-critical-fg">Confirm brought dead…</button></div>
      <p class="hint">Confirming death sets the zone to Black and closes the arrival. It needs a second confirmation.</p></section>`;
  }
  const disabled = conflict ? html`aria-disabled="true"` : '';
  return html`<section aria-labelledby="disp"><h3 id="disp" class="font-semibold">Disposition</h3>
    ${conflict ? html`<div class="mt-2">${alert('warning', 'Already recorded: Discharged by Dr Priya V at 10:41', 'Yours (Admitted) was kept as a conflict for review; the first disposition stands. Talk to Dr Priya V if this patient still needs admission.')}</div>` : ''}
    <div class="mt-2 grid grid-cols-5 gap-2" role="radiogroup" aria-label="Disposition">${dispositions.map((d) => html`<button class="chip" role="radio" aria-checked="${!conflict && chosen === d}" ${disabled}>${icon('check', 'check')}${d}</button>`)}</div>
    ${conflict ? '' : html`<div class="mt-3 flex items-center gap-3"><button class="btn btn-primary btn-lg" ${chosen ? '' : html`aria-disabled="true"`}>${chosen ? `Record: ${chosen}` : 'Record disposition'}</button>
      <p class="hint">Recorded once; the first disposition stands.</p></div>`}
    ${conflict ? '' : html`<div class="mt-5 pt-4 border-t border-border flex items-center gap-3"><button class="btn btn-outline">Record death…</button><p class="hint">Kept apart on purpose: a death sets Black and needs a confirm step.</p></div>`}
  </section>`;
}

function sheet(ctx, a, opts = {}) {
  return html`<div class="backdrop" style="position:absolute"></div><aside class="sheet w-[36rem] z-20" aria-labelledby="pv-title" role="dialog" aria-modal="true">
    <div class="flex items-start gap-4 p-5 border-b border-border">
      <span class="text-5xl font-bold num">${a.token}</span>
      <div class="flex-1 min-w-0"><h2 id="pv-title" class="text-xl">${a.name}</h2><p class="text-muted-foreground">${a.sex === 'F' ? 'Female' : 'Male'} · ${a.age} y${a.unknown ? '' : ' · UHID SYN-0412-7731'}</p><p class="text-muted-foreground">Arrived ${a.arrived}</p></div>
      <button class="btn btn-ghost" aria-label="Close patient view">${icon('close')}</button>
    </div>
    <div class="flex-1 overflow-auto p-5 space-y-6" tabindex="0" role="region" aria-label="Patient details">
      <div class="flex items-center gap-4">${a.broughtDead ? html`<span class="zone-badge xl" data-zone="none">No zone</span>` : zoneBadge(a.zone, { size: 'xl' })}<div><p class="font-semibold">${a.complaint}</p><p class="text-sm text-muted-foreground">${a.stage}</p></div></div>
      ${a.broughtDead ? '' : html`<div class="grid grid-cols-2 gap-3">
        <div class="panel p-3"><p class="eyebrow">Waiting for doctor</p><p class="mt-1">${opts.conflict ? html`<span class="text-muted-foreground">Discharged 10:41</span>` : waitTimer(a)}</p></div>
        <div class="panel p-3"><p class="eyebrow">Re-triage</p><p class="mt-1">${retriageTimer(a.r)}</p></div></div>`}
      ${a.seenBy || a.broughtDead || opts.conflict ? '' : html`<button class="btn btn-secondary">${icon('check')}Mark seen now (${now})</button>`}
      ${history(a)}
      ${dispositionSection(a, opts)}
    </div>
  </aside>`;
}

function deathConfirm(a) {
  return html`<div class="backdrop z-30"></div><div class="dialog z-40 w-[38rem] p-6" role="dialog" aria-modal="true" aria-labelledby="dc-title">
    <h2 id="dc-title" class="text-xl">Confirm brought dead</h2>
    <p class="mt-1">Check the patient in front of you. This sets the zone to Black and closes the arrival; it can't be changed from this screen afterwards.</p>
    <div class="mt-4 panel p-4 bg-muted grid grid-cols-[auto_1fr] gap-x-5 items-center"><span class="text-5xl font-bold num row-span-2">${a.token}</span>
      <p class="text-lg font-semibold">${a.name}</p><p>${a.sex === 'F' ? 'Female' : 'Male'} · about ${a.age} years · arrived ${a.arrived}</p></div>
    <div class="mt-4 grid grid-cols-2 gap-3"><div><label class="label" for="tod">Time death confirmed</label><input class="input num" id="tod" value="10:42"></div>
      <div><p class="label">Zone after saving</p><p class="min-h-8 flex items-center">${zoneBadge('black', { size: 'lg' })}</p></div></div>
    <div class="mt-6 flex justify-end gap-3"><button class="btn btn-outline btn-lg">Go back</button><button class="btn btn-critical btn-lg">Confirm brought dead · ${a.token}</button></div>
  </div>`;
}

export function render(ctx) {
  const s = ctx.state;
  let banner = '';
  if (s === 'offline') banner = html`<div class="px-4 pt-3">${alert('warning', 'Offline: board frozen at 10:39', 'New arrivals and triages since then are not shown. Timers keep counting from this workstation\'s clock. Check the Red area in person.')}</div>`;
  let body;
  const stale = ['loading', 'error'].includes(s);
  if (s === 'loading') body = html`<div class="p-4">${skeletonRows(14, 'grid-cols-[6rem_4rem_1fr_1fr]', 'h-6')}</div>${loadingLabel('board')}`;
  else if (s === 'empty') body = emptyState({ title: 'No open arrivals', body: 'Registrations appear here within a couple of seconds, sorted by zone and wait.', iconName: 'check' });
  else if (s === 'error') {
    ctx.chip = statusChip('connecting');
    body = errorState({
      title: 'The board can\'t load',
      body: 'The server returned an error for the board, so nothing here is current. Triages and dispositions saved on other devices are safe.',
      steps: ['Try again.', 'Meanwhile, check the Red area and the triage desk in person.', 'If it persists, call the system admin (reference 9C21-04).'],
      action: html`<button class="btn btn-primary">${icon('refresh')}Try again</button>`,
    });
  } else body = html`<div id="board" class="h-full" data-no-touch></div>`;
  const showBand = !['loading', 'empty', 'error'].includes(s);
  const sheetFor = { patient: '044', disposition: '044', conflict: '044', 'death-confirm': '050' }[s];
  const target = sheetFor && arrivals.find((a) => a.token === sheetFor);
  const main = html`<div class="h-full flex flex-col">${filters(ctx, { stale })}${banner}${showBand ? band(ctx) : ''}<div class="flex-1 min-h-0 p-4">${body}</div>
    ${target ? sheet(ctx, target, { chosen: s === 'disposition' ? 'Admitted' : null, conflict: s === 'conflict' }) : ''}
    ${s === 'death-confirm' ? deathConfirm(target) : ''}</div>`;
  if (s === 'offline') ctx.dataAge = '3 min';
  ctx.lockOptions = { people: [staff.doctor, { name: 'Dr Priya V', role: 'ED doctor', since: '08:00' }], device: 'Doctor workstation 1', idle: '5 min' };
  return shell(ctx, { title: 'Zone board', user: staff.doctor, main, denied: { role: 'Triage nurse (Asha R)', screen: 'the zone board', next: 'The board and dispositions are for doctors. Your re-triage list shows the same patients.' } });
}

export function mount(ctx) {
  const el = document.getElementById('board');
  if (!el) return;
  const called = calls[ctx.state] ?? {};
  const rows = (ctx.state === 'conflict'
    ? open.map((a) => (a.token === '044' ? { ...a, seenBy: 'Dr Priya V', stage: 'Discharged 10:41 · conflict logged' } : a))
    : open).map((a) => (called[a.token] ? { ...a, call: called[a.token], stage: called[a.token].unanswered ? 'Waiting doctor' : called[a.token].queued ? 'Call queued' : 'Called to display' } : a));
  grid(el, {
    rowData: rows,
    getRowId: (p) => p.data.token,
    rowClassRules: { 'row-called': (p) => Boolean(p.data.call && !p.data.call.unanswered && !p.data.call.queued) },
    columnDefs: [
      { headerName: 'Zone', field: 'zone', width: 132, cellRenderer: cell((a) => zoneBadge(a.zone)) },
      { headerName: 'Token', field: 'token', width: 92, cellClass: 'font-bold num text-base' },
      { headerName: 'Patient', field: 'name', flex: 1.2, minWidth: 190, cellRenderer: cell((a) => html`<span class="font-semibold">${a.name}</span> <span class="text-muted-foreground">${a.sex} ${a.age}</span>`) },
      { headerName: 'Complaint', field: 'complaint', flex: 1.4, minWidth: 190 },
      { headerName: 'Arrived', field: 'arrived', width: 96, cellClass: 'num' },
      { headerName: 'Waiting for doctor', field: 'waiting', width: 190, cellRenderer: cell(waitTimer) },
      { headerName: 'Re-triage', field: 'r', width: 200, sortable: false, cellRenderer: cell((a) => retriageTimer(a.r)) },
      { headerName: 'Stage', field: 'stage', flex: 1, minWidth: 150 },
      { headerName: 'Call to display', field: 'call', width: 330, sortable: false, cellRenderer: cell(callCell) },
      { headerName: 'Flags', field: 'flags', flex: 1.1, minWidth: 200, sortable: false, cellRenderer: cell(flags) },
    ],
  });
}
