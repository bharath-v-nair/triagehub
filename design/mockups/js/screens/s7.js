// S7 Live ops: health, load, latency against N1/N2, errors, sync backlog, devices last seen;
// alert when a device had backlog at last contact and hasn't been seen for 10 min (N33, B6).
import { html, icon, alert, errorState, emptyState, loadingLabel, skeletonRows } from '../ui.js';
import { shell } from '../shell.js';
import { chart, palette } from '../charts.js';
import { chartPanel, dataTable } from '../chartpanel.js';
import { grid, cell } from '../grid.js';
import { sites, devicesSeen, staff } from '../data.js';

// Deterministic synthetic series: 60 one-minute points ending 10:42.
const minutes = Array.from({ length: 60 }, (_, i) => { const m = 42 - 59 + i; const h = m < 0 ? 9 : 10; return `${h}:${String((m + 60) % 60).padStart(2, '0')}`; });
const wave = (seed, base, amp) => minutes.map((_, i) => +(base + amp * Math.sin((i + seed * 7) / 6) + amp * 0.4 * Math.sin((i * 3 + seed) / 4)).toFixed(1));
const rps = sites.map((s, i) => wave(i + 1, Math.max(0.4, s.today / 90), s.today / 400));
const p95 = minutes.map((_, i) => Math.round(170 + 40 * Math.sin(i / 7) + (i > 50 ? 30 : 0)));
const errors = minutes.map((_, i) => ([12, 13, 37, 52].includes(i) ? 2 : i % 17 === 0 ? 1 : 0));
const backlog = sites.map((s, i) => (i === 0 ? 2 : i === 1 ? 1 : 0));

function figures(ctx) {
  const total = rps.reduce((a, r) => a + r[59], 0).toFixed(1);
  const item = (label, value, note = '') => html`<div><dt class="text-sm text-muted-foreground">${label}</dt><dd class="text-xl font-semibold num">${value}${note ? html` <span class="text-sm font-normal text-muted-foreground">${note}</span>` : ''}</dd></div>`;
  return html`<dl class="panel px-5 py-3 grid grid-cols-6 gap-4 items-end">
    <div><dt class="text-sm text-muted-foreground">Health</dt><dd class="flex items-center gap-2 font-semibold mt-1">${icon('check', 'w-5 h-5')}API, database, dispatcher</dd></div>
    ${item('Requests', `${total}/s`, 'all sites')}${item('Write p95', '182 ms', 'target < 300')}${item('Read p95', '241 ms', 'target < 500')}
    ${item('Errors', '0.2%', 'last 15 min')}${item('Unsent commands', '3', 'on 2 devices')}
  </dl>`;
}

function panels(ctx, showTable) {
  return html`<div class="grid grid-cols-2 gap-4">
    ${chartPanel({ id: 'c-rps', title: 'Requests per second, by site', showTable, summary: `Steady load, ${rps.reduce((a, r) => a + r[59], 0).toFixed(1)} requests/s now; TVM is the busiest site.`, table: dataTable(['Site', 'Now', 'Peak (60 min)'], sites.map((s, i) => [s.code, rps[i][59], Math.max(...rps[i])])) })}
    ${chartPanel({ id: 'c-p95', title: 'Write latency p95, ms', showTable, summary: 'Under the 300 ms target (N1) for the whole hour; a small rise since 10:33.', table: dataTable(['Minute', 'p95 ms'], minutes.slice(-10).map((m, i) => [m, p95[50 + i]])) })}
    ${chartPanel({ id: 'c-err', title: 'Server errors per minute', showTable, summary: '7 errors in the hour, none in the last 5 minutes.', table: dataTable(['Minute', 'Errors'], minutes.map((m, i) => [m, errors[i]]).filter((r) => r[1])) })}
    ${chartPanel({ id: 'c-sync', title: 'Unsent commands at last contact, by site', showTable, summary: 'TVM has 2 unsent (one tablet), Site 2 has 1 being sent; the rest are clear.', table: dataTable(['Site', 'Unsent'], sites.map((s, i) => [s.code, backlog[i]])) })}
  </div>`;
}

function devicesPanel() {
  return html`<section class="panel" aria-labelledby="dev-t"><div class="panel-head"><h2 id="dev-t" class="panel-title">Devices, last seen</h2><span class="hint">Backlog = commands waiting on the device at its last contact</span></div>
    <div id="devices"></div></section>`;
}

export function render(ctx) {
  const s = ctx.state;
  let body;
  if (s === 'loading') body = html`<div class="space-y-4" aria-hidden="true"><div class="skeleton h-16"></div><div class="grid grid-cols-2 gap-4">${[1, 2, 3, 4].map(() => html`<div class="panel p-4 space-y-3"><div class="skeleton h-5 w-1/2"></div><div class="skeleton h-44"></div></div>`)}</div></div>${loadingLabel('operations data')}`;
  else if (s === 'empty') body = html`${figures(ctx)}<div class="panel mt-4">${emptyState({ title: 'No traffic in the last 15 minutes', body: 'All seven sites are quiet. The API and database answer health checks; a keep-warm ping runs every 10 minutes on the demo link.', iconName: 'clock' })}</div>`;
  else if (s === 'error') {
    body = errorState({
      title: 'Metrics aren\'t reaching this view',
      body: 'The ops summary endpoint failed, so the numbers here would be stale. The clinical screens are not affected by this view.',
      steps: ['Check /health/ready directly.', 'Look at the API container logs for the trace id 4bf92f35.', 'If the database is down, follow the runbook section "Database restart".'],
      action: html`<button class="btn btn-primary">${icon('refresh')}Try again</button>`,
    });
  } else {
    const banner = s === 'alert' || s === 'default'
      ? alert(s === 'alert' ? 'critical' : 'warning', s === 'alert' ? 'TVM Triage tablet 2: 2 unsent commands, not seen for 14 min' : 'TVM Triage tablet 2: 2 unsent commands at last contact (4 min ago)',
        s === 'alert' ? 'Its oldest unsent command is 16 min old (one Red triage). Call the TVM ED in-charge to find the tablet and bring it back into Wi-Fi range.' : 'Will alert if it isn\'t seen for 10 minutes.',
        s === 'alert' ? html`<button class="btn btn-outline btn-sm">Acknowledge</button>` : '')
      : '';
    const offline = s === 'offline' ? alert('warning', 'This laptop is offline: figures frozen at 10:39', 'Reconnect to see live numbers.') : '';
    body = html`<div class="space-y-4">${offline}${banner}${figures(ctx)}${panels(ctx, s === 'tables')}${devicesPanel()}</div>`;
  }
  if (s === 'offline') ctx.dataAge = '3 min';
  ctx.siteLabel = 'All sites · central';
  ctx.lockOptions = { people: [{ ...staff.admin, since: '08:30' }], device: 'Central laptop 1', idle: '5 min', central: true, aggregate: true };
  const main = html`<div class="h-full overflow-auto p-4" tabindex="0" role="region" aria-label="Live ops">${body}</div>`;
  return shell(ctx, { title: 'Live ops', user: staff.admin, main, stripRight: html`<a class="underline text-link touch-target" href="#sources">Data sources</a>`, denied: { role: 'Project coordinator (Leena J)', screen: 'live ops', next: 'This view is for the system admin. The seven-site overview has the trial figures.' } });
}

export function mount(ctx) {
  const t = palette(ctx);
  chart('c-rps', ctx, {
    grid: { left: 40, right: 52, top: 12, bottom: 28 },
    xAxis: { type: 'category', data: minutes, axisLabel: { interval: 14 } },
    yAxis: { type: 'value' },
    labelLayout: { moveOverlap: 'shiftY' },
    series: sites.map((s, i) => ({ type: 'line', name: s.code, data: rps[i], lineStyle: { width: i === 0 ? 3 : 1.5 }, endLabel: { show: true, formatter: s.code, color: t.color[i], fontWeight: 600, textBorderWidth: 0 }, labelLayout: { moveOverlap: 'shiftY' } })),
  });
  chart('c-p95', ctx, {
    grid: { left: 48, right: 24, top: 16, bottom: 28 },
    xAxis: { type: 'category', data: minutes, axisLabel: { interval: 14 } },
    yAxis: { type: 'value', max: 400 },
    series: [{ type: 'line', name: 'p95', data: p95, color: t.color[0], markLine: { symbol: 'none', silent: true, data: [{ yAxis: 300, label: { formatter: 'target 300 ms', position: 'insideEndTop', color: t.markLine.lineStyle.color, textBorderWidth: 0 } }] } }],
  });
  chart('c-err', ctx, {
    grid: { left: 40, right: 24, top: 16, bottom: 28 },
    xAxis: { type: 'category', data: minutes, axisLabel: { interval: 14 } },
    yAxis: { type: 'value', minInterval: 1 },
    series: [{ type: 'bar', data: errors, color: t.color[6] }],
  });
  chart('c-sync', ctx, {
    grid: { left: 40, right: 24, top: 16, bottom: 28 },
    xAxis: { type: 'category', data: sites.map((s) => s.code) },
    yAxis: { type: 'value', minInterval: 1 },
    series: [{ type: 'bar', data: backlog.map((v, i) => ({ value: v, itemStyle: { color: t.color[i] } })), label: { show: true, position: 'top', color: t.textStyle.color, textBorderWidth: 0 } }],
  });
  const el = document.getElementById('devices');
  if (el) {
    grid(el, {
      domLayout: 'autoHeight',
      rowData: devicesSeen,
      columnDefs: [
        { headerName: 'Device', field: 'device', flex: 1.4 },
        { headerName: 'Site', field: 'site', width: 90 },
        { headerName: 'Kind', field: 'kind', width: 130 },
        { headerName: 'Last seen', field: 'seen', width: 130 },
        { headerName: 'Backlog', field: 'backlog', width: 110, cellClass: 'num' },
        { headerName: 'Version', field: 'version', width: 110 },
        { headerName: 'Status', field: 'status', flex: 1, cellRenderer: cell((d) => html`<span data-status="${d.status === 'OK' ? 'ok' : 'attention'}" class="${d.status === 'OK' ? 'text-muted-foreground' : 'font-semibold text-alert-warning-fg'}">${d.status === 'OK' ? '' : icon('alert', 'inline w-4 h-4 mr-1')}${d.status}</span>`) },
      ],
    });
  }
}
