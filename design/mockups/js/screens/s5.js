// S5 Zone board in direction D (ADR 0019): "Needs doctor now" pinned on top, then one AG Grid grouped
// by zone (full-width group rows; a sticky copy of the current group's header stays on top while
// scrolling). Each doctor may switch their own workstation to E, zone columns of cards; both views
// use board.js for sorting, flags and waits. The patient view waits for ADR 0020 (notes); its sheet
// here is unchanged apart from the look.
import { html, icon, zoneBadge, alert, errorState, emptyState, loadingLabel, skeletonRows, statusChip } from '../ui.js';
import { shell } from '../shell.js';
import { grid, cell } from '../grid.js';
import { arrivals, staff, now, peakExtra } from '../data.js';
import { groups, needs, hasAlert, waitCell, statusCell, withCell, flagsCell, groupHead, shape, zoneChip, deadMarker, mismatch } from '../board.js';

const dispositions = ['Admitted', 'Discharged', 'Referred', 'LAMA', 'LWBS'];

// Call to the waiting-room display (ADR 0016): Yellow and Green tokens still waiting for a doctor.
const callable = (a) => ['yellow', 'green'].includes(a.zone) && !a.seenBy;
const calls = {
  called: { '038': { at: '10:40', recalls: 1 }, '040': { at: '10:41', recalls: 2 }, '041': { queued: true } },
  'call-unanswered': { '038': { at: '10:41', recalls: 0 }, '040': { unanswered: true } },
};
function callCell(a) {
  if (!callable(a)) return '';
  const c = a.call;
  if (!c) return html`<button class="btn btn-ghost btn-sm">${icon('tv')}Call ${a.token}</button>`;
  if (c.queued) return html`<span class="rt">${icon('clock')}Queued · display full</span>`;
  if (c.unanswered) return html`<span class="inline-flex items-center gap-2"><span class="rt" data-s="overdue">${icon('alert')}No answer · check with staff</span><button class="btn btn-outline btn-sm">Call ${a.token}</button></span>`;
  const what = c.recalls ? `Re-called ${c.recalls} of 2` : `Called ${c.at}`;
  return html`<span class="inline-flex items-center gap-2"><span class="rt">${icon('tv')}${what}</span>${c.recalls < 2
    ? html`<button class="btn btn-outline btn-sm">Re-call</button>`
    : html`<span class="hint">last call</span>`}</span>`;
}

// ---------- data per state ----------
function listFor(state) {
  let list = arrivals;
  if (state === 'conflict') list = list.map((a) => (a.token === '044' ? { ...a, seenBy: 'Dr Priya V', seenAfter: 12, stage: 'Discharged 10:41 · conflict logged' } : a));
  if (state === 'columns-peak') list = list.concat(peakExtra);
  const c = calls[state] ?? {};
  return list.map((a) => (c[a.token] ? { ...a, call: c[a.token] } : a));
}
const isColumns = (s) => s === 'columns' || s === 'columns-peak';

// ---------- pieces ----------
function toolbar(ctx, list, { stale = false } = {}) {
  const gs = groups(list);
  const total = gs.reduce((n, g) => n + g.rows.length, 0) + list.filter((a) => a.broughtDead).length; // everyone in the department
  const n = (v) => (stale ? '–' : v);
  const seg = [['All', total, null, true], ...gs.map((g) => [g.label, g.rows.length, g.z, false])];
  const cols = isColumns(ctx.state);
  return html`<div class="flex items-center gap-3 px-4 py-2.5">
    <div class="seg" role="group" aria-label="Show zones">${seg.map(([l, v, z, on]) => html`<button class="seg-b" aria-pressed="${on}">${z ? shape(z) : ''}${l}<span class="n">${n(v)}</span></button>`)}</div>
    <div class="seg" role="group" aria-label="My view (this workstation only)"><button class="seg-b" aria-pressed="${!cols}">${icon('table')}Table</button><button class="seg-b" aria-pressed="${cols}">${icon('columns')}Columns</button></div>
    <span class="ml-auto hint inline-flex items-center gap-2"><span class="wait-bar" style="width:28px" aria-hidden="true"><i style="width:100%;background:var(--timer-overdue-fill)"></i></span>bar fills to the zone's target wait · violet = waiting too long</span>
    <label class="sr-only" for="find">Find token or name</label>
    <div class="relative"><span class="absolute left-2.5 top-1/2 -translate-y-1/2 text-muted-foreground">${icon('search', 'w-4 h-4')}</span><input id="find" class="input pl-8 w-56" placeholder="Token or name"></div>
  </div>`;
}

function needsBand(list, { hide } = {}) {
  const items = needs(list).filter(({ a }) => a.token !== hide);
  const lead = ({ a, kind }) => (kind === 'dead' ? deadMarker() : kind === 'mismatch' ? mismatch(a) : zoneChip(a.zone));
  return html`<section class="needs mx-4 mb-2.5" aria-labelledby="nd-t">
    <div class="needs-h"><h2 id="nd-t">${icon('alert')}Needs doctor now</h2><span class="count">${items.length}</span></div>
    <ul>${items.map((it) => html`<li>
      <span>${lead(it)}</span>
      <span class="tok text-base">${it.a.token}</span>
      <span class="truncate"><strong>${it.a.name}</strong> <span class="text-muted-foreground">${it.a.sex} ${it.a.age}</span></span>
      <span class="truncate"><span class="next">${it.next}</span><span class="text-muted-foreground">${it.why}</span></span>
      <span>${waitCell(it.a)}</span>
      <button class="btn btn-primary btn-sm">Open ${it.a.token}</button></li>`)}</ul>
  </section>`;
}

function columnsView(list) {
  const card = (a) => html`<li class="zcard" data-z="${a.zone ?? 'none'}" data-token="${a.token}" ${hasAlert(a) ? html`data-alert` : ''}>
    <span class="tok">${a.token}</span><span class="who"><strong>${a.name}</strong> <span class="text-muted-foreground">${a.sex} ${a.age}</span></span>${a.seenBy ? withCell(a) : waitCell(a)}
    <span class="sub"><span>${a.complaint}</span><span>${a.mismatch ? html`<span class="flag flag-hot">${icon('arrowUp')}Rules: Red</span>` : statusCell(a)}</span></span></li>`;
  return html`<div class="zcols">${groups(list).map((g) => html`<section class="zcol" data-z="${g.z ?? 'none'}" aria-label="${g.label}">
    <header class="zcol-h">${groupHead(g)}</header><ul>${g.rows.map(card)}</ul>
    <button class="zmore" hidden>+0 more</button></section>`)}</div>`;
}

function history(a) {
  const rows = a.token === '044'
    ? [{ t: '10:29', z: 'red', by: 'Asha R', what: 'Re-triage: SpO2 89%, RR 28' }, { t: '10:16', z: 'yellow', by: 'Biju M', what: 'Breathlessness, SpO2 95%' }]
    : a.broughtDead ? [] : [{ t: a.last, z: a.zone, by: 'Asha R', what: a.fired }];
  return html`<section aria-labelledby="hist"><h3 id="hist" class="font-semibold">Triage history</h3>
    ${rows.length ? html`<ol class="mt-2 space-y-2">${rows.map((h) => html`<li class="panel p-3 flex gap-3 items-start"><time class="mono text-muted-foreground w-12">${h.t}</time>${zoneChip(h.z)}<div><p>${h.what}</p><p class="text-sm text-muted-foreground">${h.by}</p></div></li>`)}</ol>`
    : html`<p class="mt-1 text-muted-foreground">No triage. Flagged by the desk at ${a.arrived}: brought in by ambulance, no signs of life.</p>`}</section>`;
}

function dispositionSection(a, { chosen, conflict }) {
  if (a.broughtDead) {
    return html`<section aria-labelledby="disp" class="space-y-3"><h3 id="disp" class="font-semibold">Doctor's decision</h3>
      <div class="flex flex-wrap gap-3"><button class="btn btn-primary btn-lg">Start resuscitation: move to Red</button>
      <button class="btn btn-outline btn-lg">Confirm death…</button></div>
      <p class="hint">Confirming death sets Black and closes the arrival; it needs a second confirmation.</p></section>`;
  }
  const disabled = conflict ? html`aria-disabled="true"` : '';
  return html`<section aria-labelledby="disp"><h3 id="disp" class="font-semibold">Disposition</h3>
    ${conflict ? html`<div class="mt-2">${alert('warning', 'Already recorded: Discharged by Dr Priya V at 10:41', 'Yours (Admitted) was kept as a conflict for review; the first disposition stands. Talk to Dr Priya V if this patient still needs admission.')}</div>` : ''}
    <div class="mt-2 grid grid-cols-5 gap-2" role="radiogroup" aria-label="Disposition">${dispositions.map((d) => html`<button class="chip" role="radio" aria-checked="${!conflict && chosen === d}" ${disabled}>${icon('check', 'check')}${d}</button>`)}</div>
    ${conflict ? '' : html`<div class="mt-3 flex items-center gap-3"><button class="btn btn-primary btn-lg" ${chosen ? '' : html`aria-disabled="true"`}>${chosen ? `Record: ${chosen}` : 'Record disposition'}</button>
      <p class="hint">Recorded once; the first disposition stands.</p></div>`}
    ${conflict ? '' : html`<div class="mt-5 pt-4 border-t border-border flex items-center gap-3"><button class="btn btn-outline">Record death…</button><p class="hint">Kept apart: a death sets Black and needs a confirm step.</p></div>`}
  </section>`;
}

function sheet(a, opts = {}) {
  return html`<div class="backdrop" style="position:absolute"></div><aside class="sheet w-[36rem] z-20" aria-labelledby="pv-title" role="dialog" aria-modal="true">
    <div class="flex items-start gap-4 p-5 border-b border-border">
      <span class="text-5xl tok">${a.token}</span>
      <div class="flex-1 min-w-0"><h2 id="pv-title" class="text-xl">${a.name}</h2><p class="text-muted-foreground">${a.sex === 'F' ? 'Female' : 'Male'} · ${a.unknown ? `about ${a.age} y` : `${a.age} y · UHID SYN-0412-7731`} · arrived ${a.arrived}</p></div>
      <button class="btn btn-ghost" aria-label="Close patient view">${icon('close')}</button>
    </div>
    <div class="flex-1 overflow-auto p-5 space-y-6" tabindex="0" role="region" aria-label="Patient details">
      <div class="flex items-center gap-4">${a.broughtDead ? deadMarker() : zoneBadge(a.zone, { size: 'xl' })}<div><p class="font-semibold">${a.complaint}</p>${a.seenBy ? html`<p class="text-sm">${withCell(a)}</p>` : ''}</div></div>
      ${a.broughtDead ? '' : html`<div class="grid grid-cols-2 gap-3">
        <div class="panel p-3"><p class="eyebrow">Waiting for doctor</p><div class="mt-1">${opts.conflict ? html`<span class="text-muted-foreground">Discharged 10:41</span>` : waitCell(a)}</div></div>
        <div class="panel p-3"><p class="eyebrow">Re-triage</p><p class="mt-1">${statusCell(a)}</p></div></div>`}
      ${a.seenBy || a.broughtDead || opts.conflict ? '' : html`<button class="btn btn-secondary">${icon('check')}I'm taking this patient (${now})</button>`}
      ${history(a)}
      ${dispositionSection(a, opts)}
    </div>
  </aside>`;
}

function deathConfirm(a) {
  return html`<div class="backdrop z-30"></div><div class="dialog z-40 w-[38rem] p-6" role="dialog" aria-modal="true" aria-labelledby="dc-title">
    <h2 id="dc-title" class="text-xl">Confirm death · brought dead</h2>
    <p class="mt-1">Check the patient in front of you. This sets the zone to Black and closes the arrival; it can't be changed from this screen afterwards.</p>
    <div class="mt-4 panel p-4 bg-muted grid grid-cols-[auto_1fr] gap-x-5 items-center"><span class="text-5xl tok row-span-2">${a.token}</span>
      <p class="text-lg font-semibold">${a.name}</p><p>${a.sex === 'F' ? 'Female' : 'Male'} · about ${a.age} years · arrived ${a.arrived}</p></div>
    <div class="mt-4 grid grid-cols-2 gap-3"><div><label class="label" for="tod">Time death confirmed (required)</label><div class="flex gap-2"><input class="input mono" id="tod" placeholder="hh:mm"><button class="btn btn-outline">Now</button></div></div>
      <div><p class="label">Zone after saving</p><p class="min-h-8 flex items-center">${zoneBadge('black', { size: 'lg' })}</p></div></div>
    <div class="mt-6 flex justify-end gap-3"><button class="btn btn-outline btn-lg">Go back</button><button class="btn btn-dark btn-lg" aria-disabled="true">Confirm death · ${a.token}</button></div>
  </div>`;
}

export function render(ctx) {
  const s = ctx.state;
  const list = listFor(s);
  let banner = '';
  if (s === 'offline') banner = html`<div class="px-4 pb-2.5">${alert('warning', 'Offline: board frozen at 10:39', 'New arrivals and triages since then are not shown. Waits keep counting from this workstation\'s clock. Check the Red area in person.')}</div>`;
  let body;
  const stale = ['loading', 'error'].includes(s);
  if (s === 'loading') body = html`<div class="p-1">${skeletonRows(14, 'grid-cols-[6rem_12rem_1fr_10rem]', 'h-6')}</div>${loadingLabel('board')}`;
  else if (s === 'empty') body = emptyState({ title: 'No open arrivals', body: 'Registrations appear here within a couple of seconds, by zone and wait.', iconName: 'check' });
  else if (s === 'error') {
    ctx.chip = statusChip('connecting');
    body = errorState({
      title: 'The board can\'t load',
      body: 'The server returned an error for the board, so nothing here is current. Triages and dispositions saved on other devices are safe.',
      steps: ['Try again.', 'Meanwhile, check the Red area and the triage desk in person.', 'If it persists, call the system admin (reference 9C21-04).'],
      action: html`<button class="btn btn-primary">${icon('refresh')}Try again</button>`,
    });
  } else if (isColumns(s)) body = columnsView(list);
  else body = html`<div id="board" class="board-grid h-full relative" data-no-touch></div>`;
  const showBand = !['loading', 'empty', 'error'].includes(s);
  const sheetFor = { patient: '044', disposition: '044', conflict: '044', 'death-confirm': '059' }[s];
  const sheetTarget = sheetFor && list.find((a) => a.token === sheetFor);
  const main = html`<div class="h-full flex flex-col">${toolbar(ctx, list, { stale })}${banner}${showBand ? needsBand(list, { hide: s === 'conflict' ? '044' : null }) : ''}
    <div class="flex-1 min-h-0 px-4 pb-4">${body}</div>
    ${sheetTarget ? sheet(sheetTarget, { chosen: s === 'disposition' ? 'Admitted' : null, conflict: s === 'conflict' }) : ''}
    ${s === 'death-confirm' ? deathConfirm(sheetTarget) : ''}</div>`;
  if (s === 'offline') ctx.dataAge = '3 min';
  ctx.lockOptions = { people: [staff.doctor, { name: 'Dr Priya V', role: 'ED doctor', since: '08:00' }], device: 'Doctor workstation 1', idle: '5 min' };
  return shell(ctx, { title: 'Zone board', user: staff.doctor, main, denied: { role: 'Triage nurse (Asha R)', screen: 'the zone board', next: 'The board and dispositions are for doctors. Your re-triage list shows the same patients.' } });
}

// "+N more": hide the cards a column can't show and say how many (nobody is hidden silently).
function fitColumns() {
  for (const col of document.querySelectorAll('.zcol')) {
    const ul = col.querySelector('ul');
    const more = col.querySelector('.zmore');
    // Hide from the bottom, but never a card with an alert (late, re-triage due, rules disagree, Red not seen).
    const quiet = [...ul.children].filter((li) => !li.hasAttribute('data-alert')).reverse();
    const gone = [];
    more.hidden = false;
    while (ul.scrollHeight > ul.clientHeight + 1 && gone.length < quiet.length) { quiet[gone.length].hidden = true; gone.push(quiet[gone.length].dataset.token); }
    more.hidden = gone.length === 0;
    const names = gone.slice().reverse();
    more.textContent = `+${gone.length} more: ${names.slice(0, 4).join(', ')}${names.length > 4 ? '…' : ''}`;
  }
}

export function mount(ctx) {
  if (isColumns(ctx.state)) { fitColumns(); return; }
  const el = document.getElementById('board');
  if (!el) return;
  const rows = groups(listFor(ctx.state)).flatMap((g) => [{ group: g, id: `g-${g.z ?? 'none'}` }, ...g.rows.map((a) => ({ ...a, id: a.token }))]);
  const api = grid(el, {
    rowData: rows,
    getRowId: (p) => p.data.id,
    getRowHeight: (p) => (p.data.group ? 34 : 48),
    isFullWidthRow: (p) => Boolean(p.rowNode.data?.group),
    fullWidthCellRenderer: (p) => `<div class="grp-head" role="gridcell" aria-colspan="8">${groupHead(p.data.group)}</div>`,
    rowClassRules: {
      'zr-red': (p) => p.data.zone === 'red', 'zr-yellow': (p) => p.data.zone === 'yellow', 'zr-green': (p) => p.data.zone === 'green',
      'zr-none': (p) => !p.data.group && !p.data.zone,
    },
    defaultColDef: { sortable: false, resizable: true, suppressHeaderMenuButton: true },
    columnDefs: [
      { headerName: 'Token', field: 'token', width: 104, cellRenderer: cell((a) => html`<span class="tk">${shape(a.zone)}<span class="tok">${a.token}</span></span>`) },
      { headerName: 'Patient', field: 'name', width: 290, cellRenderer: cell((a) => html`<span class="inline-flex items-center gap-2"><span><strong>${a.name}</strong> <span class="text-muted-foreground">${a.sex} ${a.age}</span></span>${a.mismatch ? html`<span class="flag flag-hot">${icon('arrowUp')}Rules: Red</span>` : ''}</span>`) },
      { headerName: 'Complaint', field: 'complaint', flex: 1, minWidth: 180 },
      { headerName: 'Waiting for doctor', field: 'waiting', width: 330, autoHeight: false, cellRenderer: cell((a) => waitCell(a)) },
      { headerName: 'Re-triage / status', field: 'r', width: 290, cellRenderer: cell(statusCell) },
      { headerName: 'With', field: 'seenBy', width: 160, cellRenderer: cell(withCell) },
      { headerName: 'Call', field: 'call', width: 220, cellRenderer: cell(callCell) },
      { headerName: 'Flags', field: 'flags', width: 170, cellRenderer: cell((a) => flagsCell(a, { hot: false })) },
    ],
  });
  // Sticky group header: a copy of the current group's header above the rows while scrolling.
  const sticky = document.createElement('div');
  sticky.className = 'grp-sticky';
  sticky.hidden = true;
  el.appendChild(sticky);
  const update = () => {
    const top = api.getVerticalPixelRange().top;
    let current = null; let first = null;
    api.forEachNode((n) => { if (n.rowTop <= top) { if (n.data.group) current = n; first = n; } });
    const header = el.querySelector('.ag-header');
    sticky.style.top = `${header ? header.offsetHeight + 1 : 36}px`;
    sticky.hidden = !current || (first === current && top - current.rowTop < 2);
    if (current) sticky.innerHTML = `<div class="grp-head">${groupHead(current.data.group)}</div>`;
  };
  api.addEventListener('bodyScroll', update);
  if (ctx.state === 'scrolled') {
    api.ensureNodeVisible(api.getRowNode('046'), 'top');
    setTimeout(() => { el.querySelector('.ag-body-viewport').scrollTop -= 34; update(); }, 50);
  }
}
