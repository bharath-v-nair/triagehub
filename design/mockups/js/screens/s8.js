// S8 Seven-site overview: site modes and switch dates, today's volume, key times, completeness,
// and the stepped-wedge heatmap (sites × periods). Control/TriageHub use neutral and accent,
// never zone colours; sites use the site palette.
import { html, icon, alert, errorState, emptyState, loadingLabel } from '../ui.js';
import { shell } from '../shell.js';
import { chart, palette } from '../charts.js';
import { chartPanel, dataTable } from '../chartpanel.js';
import { grid, cell } from '../grid.js';
import { sites, periods, currentPeriod, staff } from '../data.js';

const switchIndex = (s) => periods.indexOf(s.switched.split(' ')[1]);
const live = sites.filter((s) => s.mode === 'triagehub');

function modeLabel(s) {
  return s.mode === 'triagehub'
    ? html`<span class="inline-flex items-center gap-1.5 font-semibold" data-status="triagehub">${icon('check', 'w-4 h-4')}TriageHub</span>`
    : html`<span class="inline-flex items-center gap-1.5 text-muted-foreground" data-status="control">${icon('clock', 'w-4 h-4')}Control (paper)</span>`;
}

function heatTable() {
  return html`<table class="text-sm num"><thead><tr><th class="pr-3 text-left">Site</th>${periods.map((p) => html`<th class="px-2 font-semibold">${p}</th>`)}</tr></thead>
    <tbody>${sites.map((s) => html`<tr class="border-t border-border"><th class="pr-3 text-left font-semibold">${s.code}</th>${periods.map((_, i) => html`<td class="px-2 text-center">${i >= switchIndex(s) ? 'T' : 'C'}${i > currentPeriod ? '*' : ''}</td>`)}</tr>`)}</tbody></table>
    <p class="hint mt-2">C = control (paper), T = TriageHub, * = planned.</p>`;
}

const wedgeKey = () => html`<p class="px-4 pt-1 text-xs text-muted-foreground flex flex-wrap gap-x-4">
  <span><strong class="text-foreground">C</strong> control (paper)</span><span><strong class="text-foreground">T</strong> TriageHub</span><span>Faded: planned</span><span>Outlined: current month</span></p>`;

function body(ctx) {
  const phone = ctx.device === 'phone';
  const showTable = ctx.state === 'tables';
  const low = sites.filter((s) => s.complete < 75);
  const lead = html`<div><p class="text-lg"><strong>${live.length} of 7 sites</strong> use TriageHub. Next switch: <strong>S3 on 1 Nov 2026</strong> (in 7 days).</p>
    <p class="mt-1 flex items-center gap-1.5 font-semibold text-alert-warning-fg">${icon('alert', 'w-4 h-4')}Data completeness below 75% at ${low.map((s) => s.code).join(' and ')}: follow up with the field coordinator.</p></div>`;
  return html`<div class="space-y-4">
    ${ctx.state === 'offline' ? alert('warning', 'Offline: figures from 10:39', 'Reconnect for today\'s latest counts.') : ''}
    <div class="flex items-start justify-between gap-4 flex-wrap">${lead}<p class="hint">Today, 00:00–10:42 IST · stepped-wedge schedule locked 1 Aug 2026</p></div>
    <section class="panel" aria-labelledby="sites-t"><div class="panel-head"><h2 id="sites-t" class="panel-title">Sites today</h2><span class="hint">Door-to-triage and re-triage only for TriageHub sites</span></div>
      <div id="sites-grid"></div></section>
    <div class="grid ${phone ? 'grid-cols-1' : 'grid-cols-[3fr_2fr]'} gap-4">
      ${chartPanel({ id: 'c-wedge', title: 'Stepped-wedge schedule', showTable, height: phone ? 'h-72' : 'h-64', summary: 'Sites switch from control to TriageHub one a month; October is the current period. Each cell shows that month\'s arrivals.', table: heatTable(), extra: wedgeKey() })}
      ${chartPanel({ id: 'c-today', title: 'Arrivals today by site', showTable, height: phone ? 'h-72' : 'h-64', summary: `${sites.reduce((a, s) => a + s.today, 0)} arrivals so far; TVM is busiest with ${sites[0].today}, S6 quietest with 88.`, table: dataTable(['Site', 'Arrivals'], sites.map((s) => [s.code, s.today])) })}
    </div>
  </div>`;
}

export function render(ctx) {
  const s = ctx.state;
  let content;
  if (s === 'loading') content = html`<div class="space-y-4" aria-hidden="true"><div class="skeleton h-7 w-1/2"></div><div class="panel p-4 space-y-3">${[1, 2, 3, 4, 5].map(() => html`<div class="skeleton h-6"></div>`)}</div><div class="grid grid-cols-2 gap-4"><div class="skeleton h-64"></div><div class="skeleton h-64"></div></div></div>${loadingLabel('overview')}`;
  else if (s === 'empty') content = html`<div class="panel">${emptyState({ title: 'The trial hasn\'t started yet', body: 'No periods have begun. The first period starts on 1 Aug 2026; site figures appear here from the first arrival.', iconName: 'clock' })}</div>`;
  else if (s === 'error') {
    content = errorState({
      title: 'The overview can\'t load',
      body: 'The reporting query failed. No data has been changed.',
      steps: ['Try again in a minute.', 'If it keeps failing, tell the system admin (reference 2D7E-11).'],
      action: html`<button class="btn btn-primary">${icon('refresh')}Try again</button>`,
    });
  } else content = body(ctx);
  if (s === 'offline') ctx.dataAge = '3 min';
  ctx.siteLabel = 'All sites · central';
  ctx.lockOptions = { people: [{ ...staff.coordinator, since: '09:05' }], device: ctx.device === 'phone' ? 'Phone' : 'Central laptop 2', idle: '5 min', central: true, aggregate: true };
  const main = html`<div class="h-full overflow-auto ${ctx.device === 'phone' ? 'p-3' : 'p-4'}" tabindex="0" role="region" aria-label="Seven-site overview">${content}</div>`;
  return shell(ctx, { title: 'Seven-site overview', user: staff.coordinator, main, stripRight: html`<a class="underline text-link touch-target" href="#sources">Data sources</a>`, denied: { role: 'Triage nurse (Asha R)', screen: 'the seven-site overview', next: 'The overview is for the trial team. Your site\'s work is on the re-triage list.' } });
}

export function mount(ctx) {
  const t = palette(ctx);
  const root = getComputedStyle(document.documentElement);
  const v = (n) => root.getPropertyValue(`--${n}`).trim();
  const phone = ctx.device === 'phone';
  const cells = [];
  sites.forEach((s, y) => periods.forEach((_, x) => {
    const th = x >= switchIndex(s);
    const planned = x > currentPeriod;
    const n = planned ? '' : Math.round(s.today * 26 * (0.9 + 0.05 * ((x + y) % 3)) / 100) / 10;
    cells.push({ value: [x, y, (th ? 1 : 0) + (planned ? 2 : 0)], label: `${th ? 'T' : 'C'}${n && !phone ? ` ${n}k` : ''}` });
  }));
  const fill = [v('chart-control'), v('chart-live'), v('muted'), v('accent')];
  const ink = [v('chart-control-ink'), v('chart-live-ink'), v('muted-foreground'), v('accent-foreground')];
  chart('c-wedge', ctx, {
    grid: { left: phone ? 36 : 48, right: 8, top: 8, bottom: 28 },
    xAxis: { type: 'category', data: periods, splitArea: { show: false }, axisLine: { show: false } },
    yAxis: { type: 'category', data: sites.map((s) => s.code), inverse: true, axisLine: { show: false } },
    series: [{
      type: 'heatmap',
      data: cells.map((c) => ({ value: c.value, label: { show: true, formatter: c.label, color: ink[c.value[2]], fontWeight: 600 }, itemStyle: { color: fill[c.value[2]], borderColor: c.value[0] === currentPeriod ? v('foreground') : v('card'), borderWidth: c.value[0] === currentPeriod ? 2 : 3 } })),
    }],
  });
  chart('c-today', ctx, {
    grid: { left: 40, right: 40, top: 8, bottom: 24 },
    xAxis: { type: 'value' },
    yAxis: { type: 'category', data: sites.map((s) => s.code), inverse: true },
    series: [{ type: 'bar', data: sites.map((s) => s.today), itemStyle: { color: v('chart-live') }, label: { show: true, position: 'right', color: v('foreground'), textBorderWidth: 0 } }],
  });
  const el = document.getElementById('sites-grid');
  if (el) {
    grid(el, {
      domLayout: 'autoHeight',
      rowData: sites,
      columnDefs: [
        phone
          ? { headerName: 'Site', field: 'code', width: 70, pinned: 'left', cellClass: 'font-semibold' }
          : { headerName: 'Site', field: 'name', flex: 1.4, minWidth: 220, cellRenderer: cell((s) => html`<span class="font-semibold">${s.code}</span> <span class="text-muted-foreground">${s.code === 'TVM' ? s.name : ''}</span>`) },
        { headerName: 'Mode', field: 'mode', width: phone ? 120 : 170, cellRenderer: cell((s) => (phone ? html`<span class="font-semibold">${s.mode === 'triagehub' ? 'TriageHub' : 'Control'}</span>` : modeLabel(s))) },
        ...(phone ? [] : [{ headerName: 'Switch date', field: 'switched', width: 130 }]),
        { headerName: phone ? 'Today' : 'Arrivals today', field: 'today', width: phone ? 80 : 140, cellClass: 'num' },
        { headerName: phone ? 'Complete' : 'Completeness', field: 'complete', width: phone ? 110 : 150, cellClass: 'num', cellRenderer: cell((s) => (s.complete < 75 ? html`<span class="font-semibold text-alert-warning-fg inline-flex items-center gap-1">${icon('alert', 'w-4 h-4')}${s.complete}%</span>` : `${s.complete}%`)) },
        { headerName: 'Door-to-triage, median', field: 'd2t', width: 190, cellClass: 'num', valueFormatter: (p) => (p.value == null ? 'not recorded live' : `${p.value} min`) },
        ...(phone ? [] : [{ headerName: 'Re-triage on time', field: 'onTime', width: 160, cellClass: 'num', valueFormatter: (p) => (p.value == null ? '—' : `${p.value}%`) }]),
      ],
    });
  }
}
