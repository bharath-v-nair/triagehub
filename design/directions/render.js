// D1 directions: one set of content (the mockups' synthetic data), three looks.
// Structure differs only where a direction's signature needs it; everything else is CSS tokens.
import { arrivals, staff, now, site } from '../mockups/js/data.js';

const q = new URLSearchParams(location.search);
const state = { d: q.get('d') ?? 'a', s: q.get('s') ?? 'board' };
const bare = q.has('bare');

const DIRS = {
  a: { name: 'A · Calm instrument', line: 'Warm white, slate text, one teal accent. Rows grouped by zone; every wait has a thin fuse that fills toward its target. Quiet until something is late.' },
  b: { name: 'B · Service clarity', line: 'NHS / GOV.UK plainness: white, black text, strong blue actions, big labels, yellow focus. "Needs action" is a numbered to-do list with the next step written out.' },
  c: { name: 'C · Graphite command', line: 'Dark rail and header, light grid, mono numerals. A live census bar and a freshness stamp. Reads like a control room from across the desk.' },
  d: { name: 'D · Best of (recommended)', line: "A's calm look and wait bar, B's bold next action and solid zone chips. Target shown once per zone, not per row. Only this role's screens, no side menu. About half the text of A." },
  e: { name: 'E · Zone columns', line: 'Same look as D, but the board is four columns of patient cards (Not triaged, Red, Yellow, Green) instead of one table. Load per zone is obvious; fewer patients fit.' },
};
const LEAN = ['d', 'e'];
const SIZES = { board: [1536, 864, 'Doctor workstation 1536×864'], triage: [1280, 800, 'Nurse tablet 1280×800'] };

// ---------- small helpers ----------
const P = {
  alert: '<path d="M12 3 2 20.5h20L12 3z"/><path d="M12 10v4.5M12 17.5h.01"/>',
  clock: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>',
  tv: '<rect x="3" y="5" width="18" height="12" rx="1.5"/><path d="M8.5 20.5h7"/>',
  lock: '<rect x="5" y="11" width="14" height="9.5" rx="1.5"/><path d="M8.5 11V8a3.5 3.5 0 0 1 7 0v3"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="m20 20-4.2-4.2"/>',
  offline: '<path d="M5 12.5a10 10 0 0 1 9.5-2.6M8.5 16a5 5 0 0 1 5.5-.8M12 19.5h.01M2 8.8a15 15 0 0 1 6-3.3M16.5 6.4A15 15 0 0 1 22 8.8M3 3l18 18"/>',
  up: '<path d="M12 19V5M6.5 10.5 12 5l5.5 5.5"/>',
  check: '<path d="m5 12.5 4.5 4.5L19 7.5"/>',
  board: '<rect x="3.5" y="4.5" width="17" height="15" rx="1.5"/><path d="M3.5 9.5h17M3.5 14.5h17M9 9.5v10"/>',
  list: '<path d="M9 6.5h11M9 12h11M9 17.5h11M4.5 6.5h.01M4.5 12h.01M4.5 17.5h.01"/>',
  pulse: '<path d="M3 12h4l2.5-6 5 12 2.5-6h4"/>',
  sites: '<rect x="3.5" y="3.5" width="7" height="7" rx="1"/><rect x="13.5" y="3.5" width="7" height="7" rx="1"/><rect x="3.5" y="13.5" width="7" height="7" rx="1"/><rect x="13.5" y="13.5" width="7" height="7" rx="1"/>',
  chevron: '<path d="m9.5 6 6 6-6 6"/>',
  child: '<circle cx="12" cy="6.5" r="2.5"/><path d="M8 21v-6l-2-3 3-2.5h6L18 12l-2 3v6"/>',
  user: '<circle cx="12" cy="8.5" r="3.5"/><path d="M5 20.5a7 7 0 0 1 14 0"/>',
};
const ic = (n, c = 'ic') => `<svg class="${c}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${P[n]}</svg>`;
const SHAPE = { red: '<path d="M12 3.5 21.5 20h-19z"/>', yellow: '<circle cx="12" cy="12" r="8.5"/>', green: '<rect x="4" y="4" width="16" height="16" rx="1"/>' };
const ZN = { red: 'Red', yellow: 'Yellow', green: 'Green' };
const shape = (z) => `<svg class="zs" viewBox="0 0 24 24" aria-hidden="true"><g fill="currentColor">${SHAPE[z]}</g></svg>`;
const zone = (z, label = ZN[z]) => (z ? `<span class="zb" data-z="${z}">${shape(z)}<span>${label}</span></span>` : '<span class="zb zb-none"><span>Not triaged</span></span>');

// ---------- the board's data (same rules as design/mockups/js/screens/s5.js) ----------
const order = { null: 0, red: 1, yellow: 2, green: 3 };
const open = arrivals.filter((a) => !a.broughtDead).sort((a, b) => order[a.zone] - order[b.zone] || b.waiting - a.waiting);
const count = (z) => open.filter((a) => a.zone === z).length;
const target = { red: 10, yellow: 30, green: 120 };
const needs = [
  { a: arrivals.find((x) => x.broughtDead), why: 'Brought dead, awaiting doctor', next: 'Confirm death or start resuscitation' },
  { a: arrivals.find((x) => x.mismatch), why: 'Rules say Red; nurse confirmed Yellow', next: 'Review: snake bite, SBP 86', rules: 'red' },
  ...arrivals.filter((x) => x.zone === 'red' && !x.seenBy).map((a) => ({ a, why: `Red, not seen · ${a.complaint}`, next: 'See now' })),
];

function wait(a) {
  if (a.broughtDead) return { s: 'dead', n: a.waiting, label: `${a.waiting} min since arrival`, word: 'since arrival' };
  if (a.seenBy) return { s: 'seen', n: a.waiting, label: `${a.waiting} min`, word: 'seen' };
  const t = target[a.zone];
  if (!t) return { s: 'none', n: a.waiting, label: `${a.waiting} min`, word: '' };
  const s = a.waiting > 2 * t ? 'critical' : a.waiting > t ? 'over' : a.waiting > t - 5 ? 'due' : 'ok';
  const word = { critical: 'critical', over: 'over target', due: 'near target', ok: '' }[s];
  return { s, t, n: a.waiting, ratio: Math.min(a.waiting / t, 1), over: a.waiting - t, label: `${a.waiting} min`, word };
}
function retri(a) {
  const { state: s, min } = a.r ?? {};
  if (!s) return { s: 'none', text: '' };
  return { s, text: { 'on-time': `in ${min} min`, 'due-soon': `due in ${min} min`, overdue: `overdue ${min} min`, critical: `critical · overdue ${min} min` }[s] };
}
const mismatch = (a) => `<span class="mm"><span class="mm-k">Nurse chose</span>${zone(a.zone)}<span class="mm-k">Rules say</span>${zone(a.mismatch)}</span>`;
const callable = (a) => ['yellow', 'green'].includes(a.zone) && !a.seenBy;
const flagsOf = (a) => [
  a.mismatch && `<span class="flag flag-hot">${ic('up', 'ic ic-s')}Rules: Red</span>`,
  a.offlineOrigin && `<span class="flag">${ic('offline', 'ic ic-s')}From offline tablet</span>`,
  a.unknown && '<span class="flag">Unknown patient</span>',
  a.child && `<span class="flag">${ic('child', 'ic ic-s')}Child rules</span>`,
].filter(Boolean).join('');

// ---------- wait cell: one signature per direction ----------
function waitCell(a, d) {
  const w = wait(a);
  if (w.s === 'dead' && LEAN.includes(d)) return `<span class="wt wdead">${w.n} min since arrival</span>`;
  if (LEAN.includes(d)) {
    const fuse = w.t ? `<span class="fuse" data-s="${w.s}"><i style="width:${Math.round(w.ratio * 100)}%"></i></span>` : '';
    const note = w.s === 'over' || w.s === 'critical' ? `<span class="wnote" data-s="${w.s}">${w.s === 'critical' ? 'critical · ' : ''}${w.over} min over target</span>` : w.s === 'seen' ? '<span class="wnote">doctor has seen</span>' : '';
    return `<div class="wait wait-lean" data-s="${w.s}"><span class="wn num">${w.n}<small>min</small></span>${fuse}${note}</div>`;
  }
  if (w.s === 'dead') return `<span class="wt wdead num" data-s="critical">${w.n} min since arrival</span>`;
  if (d === 'a') {
    const fuse = w.t ? `<span class="fuse" data-s="${w.s}"><i style="width:${Math.round(w.ratio * 100)}%"></i></span>` : '';
    const note = w.s === 'over' || w.s === 'critical' ? `<span class="wnote" data-s="${w.s}">${w.s === 'critical' ? 'critical · ' : ''}+${w.over}</span>` : w.t ? `<span class="wnote">of ${w.t}</span>` : w.s === 'seen' ? '<span class="wnote">seen</span>' : '';
    return `<div class="wait" data-s="${w.s}"><span class="wn num">${w.n}<small>min</small></span>${note}${fuse}</div>`;
  }
  if (d === 'b') {
    if (w.s === 'over' || w.s === 'critical') return `<span class="wt" data-s="${w.s}"><strong>${w.n} min</strong> ${w.over} over target${w.s === 'critical' ? ' (critical)' : ''}</span>`;
    if (w.s === 'due') return `<span class="wt" data-s="due"><strong>${w.n} min</strong> target ${w.t}</span>`;
    return `<span class="wt"><strong>${w.n} min</strong>${w.s === 'seen' ? ' seen' : ''}</span>`;
  }
  const tag = { critical: 'critical', over: 'over', due: 'near' }[w.s];
  return `<span class="wt num" data-s="${w.s}">${w.n}<small>min</small>${w.t ? `<em>/${w.t}</em>` : ''}${tag ? `<b>${tag}</b>` : ''}${w.s === 'seen' ? '<em>seen</em>' : ''}</span>`;
}
const rtCell = (a) => { const r = retri(a); return r.text ? `<span class="rt" data-s="${r.s}">${r.s !== 'on-time' ? ic(r.s === 'due-soon' ? 'clock' : 'alert', 'ic ic-s') : ''}${r.text}</span>` : ''; };
const callCell = (a, d) => (callable(a) ? `<button class="btn btn-ghost btn-sm">${ic('tv', 'ic ic-s')}Call ${a.token}</button>` : '');

// ---------- shell ----------
function header(title, who) {
  return `<header class="hdr">
    <div class="hdr-l"><span class="mark" aria-hidden="true">${state.d === 'b' ? 'TH' : '+'}</span><strong class="prod">TriageHub</strong>
      <span class="crumb">${LEAN.includes(state.d) ? 'GMC TVM · Emergency' : `${site.name} · ${site.unit}`}</span><span class="sep">/</span><span class="title">${title}</span></div>
    <div class="hdr-r"><span class="live"><i></i>Live${state.d === 'c' ? ' · 2 s ago' : ''}</span><span class="clock num">${now}</span>
      <span class="who"><span class="av">${who.name.replace('Dr ', '').split(' ').map((p) => p[0]).join('')}</span><span>${who.name}<small>${who.role}</small></span></span>
      <button class="btn btn-quiet">${ic('lock', 'ic ic-s')}Lock / Switch user</button></div>
  </header>`;
}
const rail = (active) => `<nav class="rail" aria-label="Screens">${[['board', 'Board'], ['list', 'Triage'], ['tv', 'Display'], ['pulse', 'Live ops'], ['sites', 'Sites']].map(([i, l]) => `<a class="${l === active ? 'on' : ''}">${ic(i)}<span>${l}</span></a>`).join('')}</nav>`;

// ---------- S5 board ----------
function filters() {
  const f = [['All', open.length], ['Not triaged', count(null), null], ['Red', count('red'), 'red'], ['Yellow', count('yellow'), 'yellow'], ['Green', count('green'), 'green']];
  return `<div class="seg" role="group" aria-label="Filter by zone">${f.map(([l, n, z], i) => `<button class="seg-b${i === 0 ? ' on' : ''}" aria-pressed="${i === 0}">${z ? shape(z) : ''}${l}<span class="cnt num">${n}</span></button>`).join('')}</div>`;
}
function census() {
  const segs = [[null, 'Not triaged'], ['red', 'Red'], ['yellow', 'Yellow'], ['green', 'Green']].map(([z, l]) => {
    const rows = open.filter((a) => a.zone === z);
    const late = rows.filter((a) => ['over', 'critical'].includes(wait(a).s)).length;
    const waiting = rows.filter((a) => !a.seenBy);
    const longest = Math.max(...waiting.map((a) => a.waiting));
    return `<div class="cs" data-z="${z ?? 'none'}" style="flex:${rows.length}"><span class="cs-n num">${rows.length}</span><span class="cs-l">${z ? shape(z) : ''}${l}</span><span class="cs-m num">longest wait ${longest}m${late ? ` · <b>${late} over target</b>` : ''}</span></div>`;
  }).join('');
  return `<section class="census" aria-label="Census"><div class="cs-bar">${segs}</div>
    <div class="cs-side"><span class="num">${open.length}</span> in department<small>Door-to-triage today 6 min median</small></div></section>`;
}
function needsBand(d) {
  if (d === 'b') {
    return `<section class="todo" aria-labelledby="todo-h"><h2 id="todo-h">Needs action now <span class="num">(${needs.length})</span></h2>
      <ol>${needs.map(({ a, why, next, rules }) => `<li><span class="todo-z">${a.broughtDead ? '<span class="zb zb-none"><span>No zone</span></span>' : rules ? mismatch(a) : zone(a.zone)}</span>
        <span class="tok num">${a.token}</span><span class="todo-p"><strong>${a.name}</strong> ${a.sex} ${a.age}<small>${why}</small></span>
        <span class="todo-next">${next}</span><span>${waitCell(a, d)}</span><button class="btn btn-primary">Open ${a.token}</button></li>`).join('')}</ol></section>`;
  }
  return `<section class="band" aria-labelledby="band-h"><div class="band-h"><h2 id="band-h">${ic('alert', 'ic')}Needs doctor now<span class="num">${needs.length}</span></h2><span class="muted">Pinned until seen</span></div>
    <ul>${needs.map(({ a, why, next, rules }) => `<li><span class="bz">${a.broughtDead ? '<span class="zb zb-none"><span>No zone</span></span>' : rules ? mismatch(a) : zone(a.zone)}</span>
      <span class="tok num">${a.token}</span><span class="bp"><strong>${a.name}</strong> <span class="muted">${a.sex} ${a.age}</span></span><span class="bw"><strong class="next">${next}</strong> · <span class="muted">${why}</span></span>
      <span class="bt">${waitCell(a, d)}</span><button class="btn btn-ghost btn-sm">Open ${a.token}</button></li>`).join('')}</ul></section>`;
}
const COLS = '<tr><th>Zone</th><th>Token</th><th>Patient</th><th>Complaint</th><th>Arrived</th><th>Waiting for doctor</th><th>Re-triage</th><th>Stage</th><th>Call to display</th><th>Flags</th></tr>';
const row = (a, d) => `<tr data-z="${a.zone ?? 'none'}"><td class="cz">${zone(a.zone)}</td><td class="tok num">${a.token}</td>
  <td class="pt"><strong>${a.name}</strong> <span class="muted">${a.sex} ${a.age}</span></td><td class="cp">${a.complaint}</td><td class="num muted">${a.arrived}</td>
  <td>${waitCell(a, d)}</td><td>${rtCell(a)}</td><td class="st">${a.stage}</td><td>${callCell(a, d)}</td><td class="fl">${flagsOf(a)}</td></tr>`;
function table(d) {
  let body;
  if (d === 'a') {
    body = [[null, 'Not triaged'], ['red', 'Red'], ['yellow', 'Yellow'], ['green', 'Green']].map(([z, l]) => {
      const rows = open.filter((a) => a.zone === z);
      const late = rows.filter((a) => ['over', 'critical'].includes(wait(a).s)).length;
      return `<tbody class="grp" data-z="${z ?? 'none'}"><tr class="gh"><th colspan="10">${z ? shape(z) : ''}<span>${l}</span><span class="num gc">${rows.length}</span>${late ? `<span class="glate">${late} waiting over target</span>` : ''}</th></tr>${rows.map((a) => row(a, d)).join('')}</tbody>`;
    }).join('');
  } else body = `<tbody>${open.map((a) => row(a, d)).join('')}</tbody>`;
  return `<div class="tbl-wrap"><table class="tbl"><thead>${COLS}</thead>${body}</table></div>`;
}
// ---------- D / E: lean board ----------
const groupRows = (z) => open.filter((a) => a.zone === z).sort((x, y) => (y.mismatch ? 1 : 0) - (x.mismatch ? 1 : 0));
const GROUPS = [[null, 'Not triaged'], ['red', 'Red'], ['yellow', 'Yellow'], ['green', 'Green']];
const chip = (z, l) => (z ? zone(z) : `<span class="zb zb-none"><span>${l}</span></span>`);
const late = (rows) => rows.filter((a) => ['over', 'critical'].includes(wait(a).s)).length;
const groupHead = (z, l, rows) => `${chip(z, l)}<span class="num gc">${rows.length}</span>${target[z] ? `<span class="gt">target ${target[z]} min</span>` : ''}${late(rows) ? `<span class="glate">${late(rows)} over target</span>` : ''}`;
const rtLean = (a) => (a.r && a.r.state !== 'on-time' ? rtCell(a) : '');
const stageLean = (a) => (['Waiting doctor', 'Waiting triage'].includes(a.stage) ? '' : `<span class="muted">${a.stage}</span>`);
const shortWhy = (n) => (n.a.zone === 'red' && !n.rules ? n.a.complaint : n.why);
function pinnedLean(d) {
  return `<section class="band" aria-labelledby="band-h"><div class="band-h"><h2 id="band-h">${ic('alert', 'ic')}Needs doctor now<span class="num">${needs.length}</span></h2></div>
    <ul>${needs.map((n) => `<li><span class="bz">${n.a.broughtDead ? '<span class="zb zb-none"><span>No zone</span></span>' : n.rules ? mismatch(n.a) : zone(n.a.zone)}</span>
      <span class="tok num">${n.a.token}</span><span class="bp"><strong>${n.a.name}</strong> <span class="muted">${n.a.sex} ${n.a.age}</span></span>
      <span class="bw"><strong class="next">${n.next}</strong><span class="muted">${shortWhy(n)}</span></span><span class="bt">${waitCell(n.a, d)}</span><button class="btn btn-primary btn-sm">Open ${n.a.token}</button></li>`).join('')}</ul></section>`;
}
const toolsLean = () => `<div class="tools">${filters()}<button class="btn btn-quiet">My zone</button><span class="sortnote legend"><span class="fuse" data-s="over"><i style="width:100%"></i></span>bar fills up to the zone's target wait · purple = waiting too long</span><label class="search">${ic('search', 'ic ic-s')}<input placeholder="Token or name" aria-label="Find token or name"></label></div>`;
function boardD(d) {
  const body = GROUPS.map(([z, l]) => { const rows = groupRows(z);
    return `<tbody class="grp" data-z="${z ?? 'none'}"><tr class="gh"><th colspan="7">${groupHead(z, l, rows)}</th></tr>${rows.map((a) => `<tr data-z="${a.zone ?? 'none'}">
      <td class="tk">${a.zone ? shape(a.zone) : '<span class="zs zs-none"></span>'}<span class="tok num">${a.token}</span></td><td class="pt"><strong>${a.name}</strong> <span class="muted">${a.sex} ${a.age}</span></td>
      <td class="cp">${a.complaint}</td><td>${waitCell(a, d)}</td><td><span class="rs">${rtLean(a)}${stageLean(a)}</span></td><td>${callCell(a, d)}</td><td><span class="fl">${flagsOf(a)}</span></td></tr>`).join('')}</tbody>`; }).join('');
  return `<div class="tbl-wrap"><table class="tbl"><thead><tr><th>Token</th><th>Patient</th><th>Complaint</th><th>Waiting for doctor</th><th>Re-triage / status</th><th>Call</th><th>Flags</th></tr></thead>${body}</table></div>`;
}
function boardE(d) {
  const card = (a) => `<li class="card" data-z="${a.zone ?? 'none'}"><div class="c1"><span class="tok num">${a.token}</span><span class="cn"><strong>${a.name}</strong> <span class="muted">${a.sex} ${a.age}</span></span>${a.mismatch ? `<span class="flag flag-hot">${ic('up', 'ic ic-s')}Rules: Red</span>` : ''}</div>${waitCell(a, d)}
    <div class="c2"><span class="cc">${a.complaint}</span><span class="rs">${rtLean(a)}${stageLean(a)}</span></div>${callable(a) || flagsOf({ ...a, mismatch: null }) ? `<div class="c3"><span class="fl">${flagsOf({ ...a, mismatch: null })}</span>${callCell(a, d)}</div>` : ''}</li>`;
  return `<div class="cols">${GROUPS.map(([z, l]) => { const rows = groupRows(z);
    return `<section class="col" data-z="${z ?? 'none'}"><header class="col-h">${groupHead(z, l, rows)}</header><ul>${rows.map(card).join('')}</ul></section>`; }).join('')}</div>`;
}

function board(d) {
  if (LEAN.includes(d)) return `<div class="app">${header('Zone board', staff.doctor)}<div class="main main-board">${toolsLean()}${pinnedLean(d)}${d === 'd' ? boardD(d) : boardE(d)}</div></div>`;
  const tools = `<div class="tools">${filters()}<button class="btn btn-quiet">My zone</button><span class="sortnote">Not triaged first, then zone and longest wait. Targets provisional: Red 10, Yellow 30, Green 120 min.</span>
    <label class="search">${ic('search', 'ic ic-s')}<input placeholder="Find token or name" aria-label="Find token or name"></label></div>`;
  const main = d === 'c' ? `${census()}${tools}${needsBand(d)}${table(d)}` : `${tools}${needsBand(d)}${table(d)}`;
  return `${d === 'c' ? rail('Board') : ''}<div class="app">${header('Zone board', staff.doctor)}<div class="main main-board">${main}</div></div>`;
}

// ---------- S3 triage ----------
const pt = arrivals.find((a) => a.token === '047');
const firstTriage = open.filter((a) => !a.zone);
const urg = (r) => ({ critical: 3000, overdue: 2000, 'due-soon': 1000 }[r.state] ?? 0) + (r.state === 'due-soon' ? -r.min : r.min);
const retriageDue = open.filter((a) => a.zone && a.r && a.r.state !== 'on-time').sort((x, y) => urg(y.r) - urg(x.r));
function triList() {
  const item = (a, sel) => { const r = retri(a); return `<li class="li${sel ? ' sel' : ''}" aria-current="${sel}"><span class="li-tok num">${a.token}</span>
    <span class="li-p"><strong>${a.name}</strong><small>${a.sex} ${a.age} · ${a.complaint}</small></span><span class="li-r">${a.zone ? zone(a.zone) : ''}<span class="rt" data-s="${r.s}">${r.text}</span></span></li>`; };
  return `<aside class="pane-l" aria-label="Patients to triage"><div class="pl-h"><h2>To triage</h2><span class="muted">${firstTriage.length + retriageDue.length} waiting</span></div>
    <p class="pl-g">First triage</p><ul>${firstTriage.map((a) => item(a, a.token === pt.token)).join('')}</ul>
    <p class="pl-g">Re-triage due</p><ul>${retriageDue.map((a) => item(a, false)).join('')}</ul></aside>`;
}
const chips = (label, opts, val, note = '') => `<div class="fld"><p class="lbl">${label}${note ? `<span class="note">${note}</span>` : ''}</p><div class="chips" role="radiogroup">${opts.map((o) => `<button class="chip" role="radio" aria-checked="${o === val}">${o === val ? ic('check', 'ic ic-s') : ''}${o}</button>`).join('')}</div></div>`;
const vital = (label, val, unit, fired) => `<button class="vt${fired ? ' fired' : ''}"><span class="vt-l">${label}</span><span class="vt-v num">${val}<small>${unit}</small></span>${fired ? `<span class="vt-f">${shape('red')}Red · ${fired}</span>` : LEAN.includes(state.d) ? '' : '<span class="vt-f vt-ok">No rule fired</span>'}</button>`;
function triage(d) {
  const tabs = ['Airway & breathing', 'Circulation', 'Disability', 'Complaints', 'Trauma'];
  const form = `<div class="pane-r">
    <div class="ph"><span class="ph-tok num">${pt.token}</span><div class="ph-p"><strong>${pt.name}</strong> <span>${pt.sex} ${pt.age}</span><small>${pt.complaint} · arrived ${pt.arrived} · waiting ${pt.waiting} min · first triage</small></div>
      <span class="rt" data-s="overdue">${ic('alert', 'ic ic-s')}overdue 8 min</span><button class="btn btn-quiet">Not this patient?</button></div>
    <nav class="tabs" aria-label="Form sections">${tabs.map((t, i) => `<a class="${i === 0 ? 'on' : ''}">${t}${i < 3 ? `<span class="done">${ic('check', 'ic ic-s')}</span>` : ''}</a>`).join('')}</nav>
    <div class="form">
      <section><h3>Airway and breathing</h3><div class="row2">${chips('Airway', ['Patent', 'Not patent'], 'Patent', LEAN.includes(d) ? '' : 'G.O. wording, proposal')}${chips('Noisy breathing / stridor', ['No', 'Yes'], 'No')}</div>
        <div class="vts">${vital('Resp. rate', 26, '/min', 'RR > 24')}${vital('SpO2', 91, '%', 'SpO2 < 95%')}</div></section>
      <section><h3>Circulation</h3><div class="vts">${vital('Pulse', 118, '/min', 'PR > 100')}${vital('Blood pressure', '104/68', 'mmHg')}${vital('Temperature', '37.4', '°C')}</div></section>
      <section><h3>Disability</h3><div class="row2">${chips('AVPU', ['Alert', 'Voice', 'Pain', 'Unresponsive'], 'Alert')}${chips('Pain score', ['0–3', '4–6', '7–10'], '0–3')}</div></section>
      <section><h3>Complaints</h3><div class="picked"><span class="lbl">Ticked</span><span class="chip on" aria-pressed="true">${shape('red')}H/o Syncope<span class="x" aria-label="Remove">×</span></span></div>
        <label class="search search-lg">${ic('search', 'ic ic-s')}<input placeholder="Search complaints, e.g. chest, fall, bite" aria-label="Search complaints"></label></section>
    </div>
    <div class="decide"><div class="sug"><span class="sug-l">Suggested zone</span><span class="sug-z">${zone('red')}</span>
        <span class="sug-r"><strong>4 rules fired:</strong> SpO2 &lt; 95% (91) · RR &gt; 24 (26) · PR &gt; 100 (118) · H/o Syncope${LEAN.includes(d) ? '' : '<small>Rules v1 provisional · demo only, not clinically approved</small>'}</span></div>
      <div class="sug-a"><button class="btn btn-secondary btn-lg">Choose another zone</button><button class="btn btn-primary btn-lg btn-confirm">Confirm ${zone('red')}</button></div></div>
  </div>`;
  const nurse = staff.nurses[0];
  return `${d === 'c' ? rail('Triage') : ''}<div class="app">${header('Triage', nurse)}<div class="main main-tri">${triList()}${form}</div></div>`;
}

// ---------- page ----------
function picker() {
  const el = document.getElementById('picker');
  if (bare) { el.remove(); return; }
  el.innerHTML = `<div class="pk-row">${Object.entries(DIRS).map(([k, v]) => `<button data-k="d" data-v="${k}" aria-pressed="${state.d === k}">${v.name}</button>`).join('')}
    <span class="pk-gap"></span>${Object.entries(SIZES).map(([k, v]) => `<button data-k="s" data-v="${k}" aria-pressed="${state.s === k}">${k === 'board' ? 'S5 Board' : 'S3 Triage'}<small>${v[2]}</small></button>`).join('')}</div>
    <p class="pk-line">${DIRS[state.d].line}</p>`;
  el.onclick = (e) => { const b = e.target.closest('button[data-k]'); if (!b) return; state[b.dataset.k] = b.dataset.v; history.replaceState(null, '', `?d=${state.d}&s=${state.s}`); draw(); };
}
function fit() {
  const f = document.getElementById('frame');
  if (bare) { f.style.transform = ''; return; }
  const [w, h] = SIZES[state.s];
  const avail = document.getElementById('stage').clientWidth - 32;
  const k = Math.min(1, avail / w);
  f.style.transform = `scale(${k})`;
  document.getElementById('stage').style.height = `${h * k + 32}px`;
}
function draw() {
  const [w, h] = SIZES[state.s];
  const f = document.getElementById('frame');
  f.dataset.dir = state.d; f.dataset.screen = state.s;
  f.className = `frame${['a', 'd', 'e'].includes(state.d) ? ' fam-a' : ''}`;
  f.style.width = `${w}px`; f.style.height = `${h}px`;
  f.innerHTML = state.s === 'board' ? board(state.d) : triage(state.d);
  document.title = `TriageHub directions · ${DIRS[state.d].name}`;
  picker(); fit();
}
if (bare) document.body.classList.add('bare');
addEventListener('resize', fit);
draw();
