// Staff wall board (ADR 0019 §10, proposal for the trial team): a read-only TV at the nurses' station,
// read across the room. Tokens only: no names, no complaints (crowded EDs, relatives nearby; DPDP).
// Same grouping, sort and waits as the doctor's board (board.js), in the D layout (zone groups top
// to bottom). Paired and locked like the waiting-room display; fed by a display-safe projection.
import { html, icon } from '../ui.js';
import { arrivals, now, site, peakExtra } from '../data.js';
import { groups, needs, waitCell, waitState, late, shape, zoneChip, deadMarker } from '../board.js';

// The display-safe projection: only these fields ever reach the wall board.
const project = (a) => ({ token: a.token, zone: a.zone ?? null, waiting: a.waiting, seenAfter: a.seenAfter, zoneSince: a.zoneSince, r: a.r, mismatch: a.mismatch, broughtDead: a.broughtDead, seenBy: a.seenBy });

// One short status line per tile, most urgent first (read at 3–5 m: no sentences).
function status(a) {
  const r = a.r ?? {};
  const t = a.zone ? 're-triage' : 'triage';
  if (a.zone === 'red' && !a.seenBy) return html`<span class="st hot">Red not seen</span>`;
  if (['overdue', 'critical'].includes(r.state)) return html`<span class="st hot">${t} late ${r.min}</span>`;
  if (late(a)) return html`<span class="st hot">${waitState(a).over} over target</span>`;
  if (r.state === 'due-soon') return html`<span class="st hot">${t} in ${r.min}</span>`;
  if (a.seenBy) return html`<span class="st">With ${a.seenBy}</span>`;
  return '';
}

function needsStrip(list) {
  const items = needs(list).map(({ a, kind }) => html`<span class="item"><span class="tok">${a.token}</span>${kind === 'dead' ? deadMarker('No signs of life')
    : kind === 'mismatch' ? html`<span class="flag flag-hot text-[20px]">${icon('arrowUp')}Rules say Red</span>` : html`${zoneChip('red')}<span>not seen</span>`}</span>`);
  return html`<section class="wall-needs" aria-labelledby="wn-h"><h2 id="wn-h">${icon('alert', 'w-6 h-6')}Needs doctor now</h2>${items}</section>`;
}

function board(list) {
  return groups(list).map((g) => html`<section class="wall-grp" aria-label="${g.label}">
    <div class="wall-grp-h">${zoneChip(g.z, g.z ? undefined : g.label)}<span><strong class="mono">${g.rows.length}</strong>${g.target ? html` · <span class="target">target ${g.target} min</span>` : ''}</span>${g.late ? html`<span class="late">${g.late} over target</span>` : ''}</div>
    <ol class="wall-items">${g.rows.map((a) => html`<li class="wall-item" data-z="${a.zone ?? 'none'}"><span class="tok">${a.token}</span>
      <span class="meta">${a.seenBy ? '' : waitCell(a, { note: false })}${status(a)}</span></li>`)}</ol></section>`);
}

export function render(ctx) {
  const s = ctx.state;
  const list = (s === 'peak' ? arrivals.concat(peakExtra) : arrivals).map(project);
  const head = html`<header class="wall-h"><span class="font-bold flex items-center gap-2">TriageHub<span class="synthetic-tag">Synthetic</span></span>
    <span class="text-muted-foreground">${site.short} · ${site.unit} · staff board</span>
    ${s === 'offline' ? html`<span class="status-chip" data-status="offline" role="status">${icon('offline')}Not live · last update 10:39</span>` : html`<span class="status-chip" data-status="live" role="status"><span class="dot"></span>Live</span>`}
    <time class="clock" datetime="2026-10-25T${now}+05:30">${now}</time></header>`;
  if (s === 'denied') {
    return html`<main class="wall dark-surface items-center justify-center text-center">${head}<div class="m-auto"><p class="text-[28px]">Not paired</p>
      <p class="mono text-[96px] font-semibold tracking-widest mt-4">K7Q-42M</p><p class="text-muted-foreground text-[22px] mt-4">An admin enters this code on Live ops to pair this screen to ${site.short} Emergency.</p></div></main>`;
  }
  const stale = s === 'offline' ? html`<p class="wall-stale" role="alert">${icon('offline', 'w-8 h-8')}Not live · board as of 10:39 · check the Red area in person</p>` : '';
  return html`<main class="wall ${s === 'offline' ? 'stale' : ''}">${head}${stale}${needsStrip(list)}${board(list)}
    <footer class="wall-legend"><span class="inline-flex items-center gap-2"><span class="wait-bar" style="width:40px" aria-hidden="true"><i style="width:100%;background:var(--timer-due-soon-edge)"></i></span>bar fills to the zone's target · violet = waiting too long</span><span class="inline-flex items-center gap-2">${shape('red', 'w-4 h-4')} Red ${shape('yellow', 'w-4 h-4 ml-3')} Yellow ${shape('green', 'w-4 h-4 ml-3')} Green</span></footer></main>`;
}
