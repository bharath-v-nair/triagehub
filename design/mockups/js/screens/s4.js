// S4 Re-triage list: the left pane of the nurse tablet (design brief: two panes).
import { html, icon, zoneBadge, zoneText, retriageTimer, emptyState, errorState, alert, loadingLabel } from '../ui.js';
import { shell } from '../shell.js';
import { arrivals, staff } from '../data.js';

const waiting = arrivals.filter((a) => !a.broughtDead && a.stage !== 'With doctor');
const urgency = { critical: 0, overdue: 1, 'due-soon': 2, 'on-time': 3 };
const byDue = (a, b) => urgency[a.r.state] - urgency[b.r.state] || (a.r.state === 'on-time' ? a.r.min - b.r.min : b.r.min - a.r.min);

function row(a, { selected, unsent } = {}) {
  return html`<li><button class="w-full text-left zone-stripe stripe-${a.zone ?? 'none'} px-3 py-2.5 flex items-center gap-3 border-b border-border ${selected ? 'bg-accent' : 'bg-card hover:bg-muted'}" ${selected ? html`aria-current="true"` : ''}>
    <span class="w-14 shrink-0"><span class="block text-2xl font-bold num leading-none">${a.token}</span>${a.zone ? html`<span class="block text-xs mt-1">${zoneText(a.zone)}</span>` : html`<span class="block text-xs mt-1 text-muted-foreground font-semibold">New</span>`}</span>
    <span class="min-w-0 flex-1">
      <span class="block font-semibold leading-tight">${a.name}</span>
      <span class="flex items-center gap-2 mt-1 text-sm"><span class="text-muted-foreground">${a.sex} ${a.age} · ${a.door ? `arrived ${a.arrived}` : `last ${a.last}`}</span>${unsent ? html`<span class="inline-flex items-center gap-1 font-semibold text-alert-warning-fg">${icon('sync', 'w-4 h-4')}Not sent</span>` : ''}</span>
    </span>
    <span class="shrink-0">${retriageTimer(a.r)}</span>
  </button></li>`;
}

function group(title, list, opts) {
  if (!list.length) return '';
  return html`<li><h3 class="sticky top-0 z-10 bg-muted px-3 py-1.5 text-sm font-semibold flex items-center gap-2 border-b border-border">${title}<span class="text-muted-foreground font-normal">${list.length}</span></h3>
    <ul>${list.map((a) => row(a, { selected: opts.selected === a.token, unsent: opts.unsent === a.token }))}</ul></li>`;
}

export function retriageList(ctx, { selected, filter = 'all', unsent, override } = {}) {
  let list = waiting;
  if (override) list = list.map((a) => (a.token === override.token ? { ...a, ...override } : a));
  const due = list.filter((a) => a.r.state !== 'on-time');
  if (filter === 'due') list = due;
  const notTriaged = list.filter((a) => !a.zone).sort(byDue);
  const zones = ['red', 'yellow', 'green'].map((z) => [z, list.filter((a) => a.zone === z).sort(byDue)]);
  return html`<nav class="h-full flex flex-col bg-card border-r border-border" aria-label="Patients waiting">
    <div class="p-3 space-y-3 border-b border-border">
      <div class="flex items-center justify-between"><h2 class="text-lg">Waiting <span class="text-muted-foreground font-normal">${waiting.length}</span></h2>
        <button class="btn btn-outline">${icon('scan')}Scan slip</button></div>
      <div class="tabs w-full" role="tablist" aria-label="Filter">
        <button class="tab flex-1 min-h-12" role="tab" aria-selected="${filter === 'all'}">All</button>
        <button class="tab flex-1 min-h-12" role="tab" aria-selected="${filter === 'due'}">Due and overdue · ${due.length}</button>
      </div>
    </div>
    <ul class="flex-1 overflow-auto" tabindex="0" aria-label="Patients by zone">
      ${group(html`<span class="zone-badge" data-zone="none">Not triaged</span>`, notTriaged, { selected, unsent })}
      ${zones.map(([z, l]) => group(zoneBadge(z), l, { selected, unsent }))}
      ${list.length === 0 ? html`<li class="p-6 text-muted-foreground">Nobody due right now.</li>` : ''}
    </ul>
  </nav>`;
}

export function listSkeleton() {
  return html`<div class="h-full bg-card border-r border-border p-3 space-y-3" aria-hidden="true">
    <div class="skeleton h-8 w-1/2"></div><div class="skeleton h-12"></div>
    ${Array.from({ length: 7 }, () => html`<div class="flex gap-3 items-center"><div class="skeleton h-10 w-14"></div><div class="flex-1 space-y-2"><div class="skeleton h-4"></div><div class="skeleton h-3 w-1/2"></div></div><div class="skeleton h-6 w-20"></div></div>`)}
  </div>`;
}

export function twoPane(left, right) {
  return html`<div class="h-full grid grid-cols-[25rem_minmax(0,1fr)] grid-rows-[minmax(0,1fr)]">${left}<div class="min-h-0 h-full relative">${right}</div></div>`;
}

export const nurse = staff.nurses[0];
export const tabletDenied = { role: 'DEO (Shabna T)', screen: 'the triage screens', next: 'Triage is recorded by nurses. Switch to your own sign-in, or go back to registration.' };

function summary(ctx) {
  const due = waiting.filter((a) => a.r.state !== 'on-time');
  const worst = due.filter((a) => a.r.state === 'critical');
  return html`<div class="h-full overflow-auto p-8">
    ${ctx.state === 'offline' ? html`<div class="mb-6">${alert('warning', 'Offline: reminders are worked out on this tablet', 'Due and overdue times use the last triages this tablet knows about (3 min ago) and its own clock. New arrivals from the desk appear when the connection returns.')}</div>` : ''}
    ${emptyState({ iconName: 'users', title: 'Choose a patient to triage', body: 'Pick from the list, or scan the token slip or wristband. Overdue patients are at the top of each zone.', action: html`<button class="btn btn-primary btn-lg">${icon('scan')}Scan slip or wristband</button>` })}
    <div class="panel p-4 max-w-md mx-auto"><p class="font-semibold">${due.length} due or overdue</p>
      <p class="text-muted-foreground mt-1">${worst.length ? `Most urgent: token ${worst[0].token}, Red, re-triage overdue ${worst[0].r.min} min.` : 'None critical.'}</p>
      ${worst.length ? html`<button class="btn btn-primary btn-lg mt-3">Re-triage ${worst[0].token}</button>` : ''}</div>
  </div>`;
}

export function render(ctx) {
  const s = ctx.state;
  let main;
  if (s === 'loading') main = html`${twoPane(listSkeleton(), html`<div class="p-8 space-y-4" aria-hidden="true"><div class="skeleton h-8 w-1/3"></div><div class="skeleton h-40"></div></div>`)}${loadingLabel('patients')}`;
  else if (s === 'empty') {
    main = twoPane(html`<nav class="h-full bg-card border-r border-border" aria-label="Patients waiting"><div class="p-3 border-b border-border"><h2 class="text-lg">Waiting <span class="text-muted-foreground font-normal">0</span></h2></div>
      <p class="p-6 text-muted-foreground">Nobody waiting. New arrivals from the desk appear here.</p></nav>`,
    emptyState({ title: 'No one is waiting for triage', body: 'New registrations appear in the list within a couple of seconds.', iconName: 'check' }));
  } else if (s === 'error') {
    main = twoPane(retriageList(ctx), errorState({
      title: 'Can\'t refresh the list',
      body: 'The server answered with an error, so this list may be missing patients registered in the last few minutes. What you see is from 10:39.',
      steps: ['Pull to refresh or tap Try again.', 'If a patient has a slip but isn\'t listed, scan the slip: the tablet creates a linked record.', 'If it persists, tell the system admin.'],
      action: html`<button class="btn btn-primary btn-lg">${icon('refresh')}Try again</button>`,
    }));
  } else {
    main = twoPane(retriageList(ctx, { filter: s === 'due-only' ? 'due' : 'all' }), summary(ctx));
  }
  if (s === 'offline') ctx.dataAge = '3 min';
  return shell(ctx, { title: 'Re-triage', user: nurse, main, denied: tabletDenied, stripRight: html`<span>Re-triage times: v1 provisional (Red 15, Yellow 15, Green 60 min)</span>` });
}
