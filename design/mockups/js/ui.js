// Mockup building blocks. Each helper returns the markup the Angular component will render,
// so steps 1.7–1.11 can lift the structure and classes as they are.
import { zones } from '../tokens/tokens.js';

class Safe {
  constructor(s) { this.s = s; }
  toString() { return this.s; }
}
const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const flat = (v) => (v == null ? '' : Array.isArray(v) ? v.map(flat).join('') : v instanceof Safe ? v.s : esc(v));

// Tagged template: interpolated strings are escaped, nested html`` is kept, booleans print as
// "true"/"false" (for aria-*), null and undefined print nothing.
export const html = (strings, ...vals) => new Safe(strings.reduce((a, s, i) => a + s + (i < vals.length ? flat(vals[i]) : ''), ''));
export const raw = (s) => new Safe(s);

// ---------- Icons (inline SVG, decorative: the text next to them carries the meaning) ----------
const paths = {
  triangle: '<path d="M12 3 22.5 21h-21z" fill="currentColor"/>',
  circle: '<circle cx="12" cy="12" r="10" fill="currentColor"/>',
  square: '<rect x="2.5" y="2.5" width="19" height="19" rx="1" fill="currentColor"/>',
  cross: '<path d="M4.5 2 12 9.5 19.5 2 22 4.5 14.5 12 22 19.5 19.5 22 12 14.5 4.5 22 2 19.5 9.5 12 2 4.5z" fill="currentColor"/>',
  lock: '<rect x="4" y="10" width="16" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/>',
  unlock: '<rect x="4" y="10" width="16" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 7.5-2"/>',
  offline: '<path d="M2 8.8a16 16 0 0 1 5-2.9M22 8.8A16 16 0 0 0 11 4.6M5 12.5a11 11 0 0 1 4-2M19 12.5a11 11 0 0 0-2.5-1.6M8.5 16a6 6 0 0 1 7 0M3 3l18 18"/><circle cx="12" cy="19.5" r="1" fill="currentColor"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-4-4"/>',
  printer: '<path d="M6 9V3h12v6M6 18H4a1 1 0 0 1-1-1v-6a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v6a1 1 0 0 1-1 1h-2"/><rect x="6" y="14" width="12" height="7"/>',
  alert: '<path d="M12 3 22 20H2z"/><path d="M12 10v4"/><circle cx="12" cy="17" r="0.6" fill="currentColor"/>',
  info: '<circle cx="12" cy="12" r="9.5"/><path d="M12 11v6"/><circle cx="12" cy="7.5" r="0.6" fill="currentColor"/>',
  check: '<path d="m4 12.5 5 5L20 6.5"/>',
  clock: '<circle cx="12" cy="12" r="9.5"/><path d="M12 7v5l3 2"/>',
  user: '<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>',
  users: '<circle cx="9" cy="8" r="3.5"/><path d="M2.5 20a6.5 6.5 0 0 1 13 0M16 4.6a3.5 3.5 0 0 1 0 6.8M18 14a6.5 6.5 0 0 1 3.5 6"/>',
  chevron: '<path d="m9 5 7 7-7 7"/>',
  close: '<path d="M6 6l12 12M18 6 6 18"/>',
  refresh: '<path d="M20 11a8 8 0 0 0-14.5-4.5L4 8M4 4v4h4M4 13a8 8 0 0 0 14.5 4.5L20 16M20 20v-4h-4"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  scan: '<path d="M3 7V4h3M21 7V4h-3M3 17v3h3M21 17v3h-3M7 8v8M10 8v8M13 8v8M17 8v8"/>',
  shield: '<path d="M12 3 4 6v6c0 4.5 3.5 8 8 9 4.5-1 8-4.5 8-9V6z"/>',
  sync: '<path d="M4 12a8 8 0 0 1 14-5.3L20 9M20 4v5h-5M20 12a8 8 0 0 1-14 5.3L4 15M4 20v-5h5"/>',
  backspace: '<path d="M21 5H8l-5 7 5 7h13z"/><path d="m12 9 6 6M18 9l-6 6"/>',
  heart: '<path d="M3 9.5h4l2-4 3 9 2-5h7"/>',
  arrowUp: '<path d="M12 20V5M6 11l6-6 6 6"/>',
  arrowDown: '<path d="M12 4v15M6 13l6 6 6-6"/>',
  tv: '<rect x="2.5" y="4" width="19" height="13" rx="1.5"/><path d="M8 21h8"/>',
  columns: '<rect x="3" y="4" width="5" height="16" rx="1"/><rect x="9.5" y="4" width="5" height="16" rx="1"/><rect x="16" y="4" width="5" height="16" rx="1"/>',
  table: '<rect x="3" y="4" width="18" height="16" rx="1.5"/><path d="M3 10h18M3 15h18M9 4v16"/>',
  external: '<path d="M14 4h6v6M20 4l-9 9M18 14v6H4V6h6"/>',
};
const filled = new Set(['triangle', 'circle', 'square', 'cross']);
export function icon(name, cls = '') {
  const body = paths[name];
  const stroke = filled.has(name) ? '' : ' fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"';
  return raw(`<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false" class="${cls}"${stroke}>${body}</svg>`);
}

// ---------- Zone ----------
export const zoneLabel = (z) => zones[z]?.label ?? z;
export function zoneBadge(z, { size = '', suffix = '' } = {}) {
  if (!z) return html`<span class="zone-badge ${size}" data-zone="none">Not triaged</span>`;
  if (z === 'incomplete') return html`<span class="zone-badge ${size}" data-zone="incomplete">Incomplete</span>`;
  return html`<span class="zone-badge ${size}" data-zone="${z}">${icon(zones[z].icon)}${zones[z].label}${suffix}</span>`;
}
export function zoneText(z, text) {
  return html`<span class="zone-text" data-zone="${z}">${icon(zones[z].icon)}${text ?? zones[z].label}</span>`;
}

// ---------- Timers: state + words, never colour alone ----------
const timerIcon = { 'on-time': 'clock', 'due-soon': 'clock', overdue: 'alert', critical: 'alert' };
export function timer(state, text) {
  return html`<span class="timer" data-timer="${state}">${state === 'on-time' ? '' : icon(timerIcon[state])}${text}</span>`;
}
// Re-triage due: minutes until due (negative = overdue). critical after 2× the interval.
export function retriageTimer(r) {
  if (!r) return html`<span class="hint">—</span>`;
  if (r.state === 'on-time') return timer('on-time', `in ${r.min} min`);
  if (r.state === 'due-soon') return timer('due-soon', `due in ${r.min} min`);
  if (r.state === 'overdue') return timer('overdue', `overdue ${r.min} min`);
  return timer('critical', `critical · overdue ${r.min} min`);
}

// ---------- Connection status chip ----------
export function statusChip(kind, age) {
  if (kind === 'connecting') return html`<span class="status-chip" data-status="connecting" role="status">${icon('sync')}Connecting to live server…</span>`;
  if (kind === 'offline') return html`<span class="status-chip" data-status="offline" role="status">${icon('offline')}Offline · data from ${age ?? '3 min'} ago</span>`;
  if (kind === 'polling') return html`<span class="status-chip" data-status="polling" role="status">${icon('refresh')}Updates every 10 s</span>`;
  if (kind === 'unsynced') return html`<span class="status-chip" data-status="unsynced" role="status">${icon('alert')}1 not sent · 2 min</span>`;
  return html`<span class="status-chip" data-status="live" role="status"><span class="dot"></span>Live</span>`;
}

// ---------- Generic states ----------
export function alert(tone, title, body, action = '') {
  const ic = { info: 'info', warning: 'alert', critical: 'alert', 'critical-solid': 'alert' }[tone];
  return html`<div class="alert" data-tone="${tone}" role="${tone.startsWith('critical') ? 'alert' : 'status'}">${icon(ic)}
    <div class="flex-1 min-w-0"><p class="alert-title">${title}</p>${body ? html`<p class="mt-0.5">${body}</p>` : ''}</div>${action}</div>`;
}

export function emptyState({ title, body, action = '', iconName = 'check' }) {
  return html`<div class="flex flex-col items-center justify-center text-center gap-3 py-16 px-6">
    <span class="inline-flex items-center justify-center w-14 h-14 rounded-full bg-muted text-muted-foreground">${icon(iconName, 'w-7 h-7')}</span>
    <h2 class="text-lg">${title}</h2><p class="text-muted-foreground max-w-md">${body}</p>${action}</div>`;
}

export function errorState({ title, body, steps = [], action = '' }) {
  return html`<div class="max-w-xl mx-auto my-12 px-6"><div class="panel p-6">
    <div class="flex items-start gap-3"><span class="text-alert-critical-fg mt-0.5">${icon('alert', 'w-6 h-6')}</span>
    <div><h2 class="text-lg">${title}</h2><p class="mt-1">${body}</p>
    ${steps.length ? html`<p class="mt-4 font-semibold">What to do</p><ol class="mt-1 list-decimal pl-5 space-y-1">${steps.map((s) => html`<li>${s}</li>`)}</ol>` : ''}
    <div class="mt-5 flex flex-wrap gap-3">${action}</div></div></div></div></div>`;
}

export function deniedState({ role, screen, next }) {
  return html`<div class="max-w-xl mx-auto my-12 px-6"><div class="panel p-6">
    <div class="flex items-start gap-3"><span class="text-muted-foreground mt-0.5">${icon('shield', 'w-6 h-6')}</span>
    <div><h2 class="text-lg">You don't have access to ${screen}</h2>
    <p class="mt-1">You're signed in as <strong>${role}</strong>. ${next}</p>
    <div class="mt-5 flex flex-wrap gap-3"><button class="btn btn-primary">Go to my screen</button><button class="btn btn-outline">${icon('users')}Switch user</button></div>
    <p class="hint mt-4">Access is set per role by the system admin. Each attempt is recorded in the audit log.</p></div></div></div></div>`;
}

export function skeletonRows(n, cols = 'grid-cols-[6rem_1fr_8rem_6rem]', h = 'h-5') {
  return html`<div class="space-y-3" aria-hidden="true">${Array.from({ length: n }, () => html`<div class="grid ${cols} gap-4 items-center">
    <div class="skeleton ${h}"></div><div class="skeleton ${h}"></div><div class="skeleton ${h}"></div><div class="skeleton ${h}"></div></div>`)}</div>`;
}
export const loadingLabel = (what) => html`<p class="sr-only" role="status">Loading ${what}…</p>`;

export function kbd(k) { return html`<kbd class="kbd">${k}</kbd>`; }
