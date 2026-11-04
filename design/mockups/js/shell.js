// App shell for staff screens: top bar with the Synthetic tag (ADR 0019 §8), and the states every screen shares
// (locked, permission denied, cold start). Screens pass their own main content per state.
import { html, icon, statusChip, deniedState, alert } from './ui.js';
import { site, staff, now } from './data.js';

export const initials = (name) => name.replace(/^Dr /, '').split(' ').map((p) => p[0]).join('');

export function connection(state) {
  if (state === 'offline') return 'offline';
  if (state === 'cold-start') return 'connecting';
  return 'live';
}

function topBar(ctx, { title, user, locked }) {
  const big = ctx.density === 'comfortable';
  const compactSite = ctx.device === 'phone';
  return html`<header class="flex items-center gap-3 px-4 ${big ? 'h-16' : 'h-12'} bg-card border-b border-border">
    <span class="font-bold tracking-tight flex items-center gap-2">
      <span class="inline-flex items-center justify-center w-6 h-6 rounded bg-foreground text-background" aria-hidden="true">${icon('plus', 'w-4 h-4')}</span>
      <span class="${compactSite ? 'sr-only' : ''}">TriageHub</span><span class="synthetic-tag" title="Synthetic data · demo only, not for clinical use">Synthetic</span></span>
    <span class="text-muted-foreground ${compactSite ? 'hidden' : ''}" aria-hidden="true">/</span>
    <span class="text-muted-foreground truncate ${compactSite ? 'hidden' : ''}">${ctx.siteLabel ?? `${site.name} · ${site.unit}`}</span>
    <h1 class="${big ? 'text-lg' : 'text-base'} ml-1 truncate min-w-0">${title}</h1>
    <div class="ml-auto flex items-center gap-3 shrink-0">
      ${ctx.chip ?? statusChip(connection(ctx.state), ctx.dataAge)}
      <time class="num text-muted-foreground ${compactSite ? 'hidden' : ''}" datetime="2026-10-25T${now}+05:30">${now}</time>
      ${locked || !user ? '' : html`<span class="hidden lg:flex items-center gap-2 text-sm"><span class="inline-flex items-center justify-center w-8 h-8 rounded-full bg-muted font-semibold" aria-hidden="true">${initials(user.name)}</span><span><span class="font-semibold">${user.name}</span> <span class="text-muted-foreground">· ${user.role}</span></span></span>`}
      ${ctx.lockable === false || locked ? '' : compactSite
        ? html`<button class="btn btn-outline" aria-label="Lock / Switch user">${icon('lock')}</button>`
        : html`<button class="btn btn-outline ${big ? '' : 'btn-sm'}">${icon('lock')}<span>Lock / Switch user</span></button>`}
    </div>
  </header>`;
}

// A thin strip only for screen-level links (central screens); the synthetic notice is the tag.
function strip(ctx, right) {
  return right ? html`<div class="synthetic-strip justify-end">${right}</div>` : '';
}

// Lock = hide (ADR 0009): no patient data in the page, staff on this device listed for resume.
export function lockScreen(ctx, { people = staff.nurses, device = 'Triage tablet 2', idle = '2 min', central = false, aggregate = false, offline = false } = {}) {
  const big = ctx.density === 'comfortable';
  const what = aggregate ? 'screen hidden' : 'patient data hidden';
  const head = html`<div class="flex items-center gap-3">
      <span class="inline-flex items-center justify-center w-11 h-11 rounded-full bg-muted">${icon('lock', 'w-6 h-6')}</span>
      <div><h2 id="lock-title" class="text-2xl">Locked · ${what}</h2>
      <p class="text-muted-foreground">${device} · locked after ${idle} idle. Nothing is lost${central ? '' : '; drafts stay with their author'}.</p></div>
    </div>`;
  if (central) {
    const p = people[0];
    return html`<section class="h-full overflow-auto" aria-labelledby="lock-title"><div class="max-w-xl mx-auto px-6 py-10">${head}
      <form class="panel p-6 mt-8 space-y-4" onsubmit="return false"><p class="text-lg font-semibold">${p.name} <span class="text-muted-foreground font-normal">· ${p.role}</span></p>
        <div><label class="label" for="lpw">Password</label><input class="input" id="lpw" type="password" autocomplete="current-password"></div>
        <div class="flex flex-wrap gap-3"><button class="btn btn-primary">Resume</button><button class="btn btn-outline">Use passkey</button><button class="btn btn-ghost">Not ${p.name}? Sign in</button></div>
        <p class="hint">Central laptops resume with your password or passkey (ADR 0009).</p></form></div></section>`;
  }
  return html`<section class="h-full overflow-auto" aria-labelledby="lock-title">
   <div class="max-w-3xl mx-auto px-6 ${big ? 'py-10' : 'py-8'}">
    ${head}
    ${ctx.lockNotice ?? ''}
    ${people.length ? html`<h3 class="mt-8 mb-3 font-semibold">Tap your name to resume</h3>
    <ul class="grid ${people.length > 2 ? 'grid-cols-3' : 'grid-cols-2'} gap-3" role="list">
      ${people.map((p) => html`<li><button class="w-full text-left panel ${big ? 'p-4 min-h-24' : 'p-3'} flex items-center gap-3 hover:bg-muted">
        <span class="inline-flex items-center justify-center w-12 h-12 rounded-full bg-secondary font-semibold text-lg" aria-hidden="true">${initials(p.name)}</span>
        <span><span class="block font-semibold text-lg">${p.name}</span><span class="block text-muted-foreground text-sm">${p.role} · since ${p.since}</span></span></button></li>`)}
    </ul>` : html`<div class="mt-8 panel p-6"><p class="font-semibold">Nobody is signed in on this device this shift.</p><p class="text-muted-foreground mt-1">Start with a shift sign-in (username and password, once per shift).</p></div>`}
    <div class="mt-8 flex flex-wrap items-center gap-3">
      <button class="btn btn-outline btn-lg" ${offline ? html`aria-disabled="true" aria-describedby="nosign"` : ''}>${icon('user')}Someone else? Shift sign-in</button>
      <span class="hint" id="nosign">${offline ? 'Shift sign-in needs the network; it comes back when the tablet reconnects.' : 'Patient data stays hidden until a signed-in person resumes.'}</span>
    </div>
   </div></section>`;
}

export function shell(ctx, { title, main, user, stripRight, denied }) {
  const locked = ctx.state === 'locked';
  let body = main;
  if (locked) body = ctx.lockView ?? lockScreen(ctx, ctx.lockOptions);
  else if (ctx.state === 'denied' && denied) body = deniedState(denied);
  const coldNote = ctx.state === 'cold-start'
    ? html`<div class="px-4 pt-3">${alert('info', 'Showing a saved snapshot while the live server wakes up', 'The demo runs on free hosting that sleeps when idle; waking takes about a minute. Live data replaces this view without a reload.')}</div>`
    : '';
  return html`<a href="#main" class="sr-only focus:not-sr-only focus:absolute focus:top-2 focus:left-2 focus:z-50 btn btn-primary">Skip to content</a>
  <div class="h-screen flex flex-col overflow-hidden">
    ${topBar(ctx, { title, user, locked })}
    ${strip(ctx, stripRight)}
    ${coldNote}
    <main id="main" class="flex-1 min-h-0 relative">${body}</main>
  </div>`;
}
