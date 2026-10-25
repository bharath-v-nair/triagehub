// S6 Waiting-room display (43", read at 5–10 m), call-first layout (ADR 0016): a large "Now calling"
// banner on top, then Waiting to see a nurse (triage), Yellow waiting and Green waiting panels, then
// one neutral "With doctor" line (all zones, Red included). Red has no panel and no count. Tokens
// only; both languages at once, order is a site setting (English first by default), never rotating.
// At most 3 token rows per panel; overflow pages every 15 s; the banner never pages and keeps a fixed
// height. A new call or re-call lights the banner for 4 s (no sound in Phase 1). Dark; no fixed bright
// bars; the layout drifts every few minutes against burn-in (N28, LLD §4.7).
// Malayalam strings are drafts for a native speaker to check (see docs/design/approval.md).
import { html, icon } from '../ui.js';
import { zones } from '../../tokens/tokens.js';
import { arrivals, site, now } from '../data.js';

const PER_PAGE = 6; // 2 columns × 3 rows
const MAX_CALLS = 2; // banner slots, newest on the left; a further call waits for a free slot and
// its 2-minute hold and re-call count start only when it reaches the banner (S5 shows it as queued)

const open = arrivals.filter((a) => !a.broughtDead).sort((a, b) => a.token.localeCompare(b.token));
const lists = {
  triage: open.filter((a) => !a.zone).map((a) => a.token),
  yellow: open.filter((a) => a.zone === 'yellow' && !a.seenBy).map((a) => a.token),
  green: open.filter((a) => a.zone === 'green' && !a.seenBy).map((a) => a.token),
  // Red goes straight into the resuscitation area, so a Red token is "with doctor" from triage on.
  doctor: open.filter((a) => a.zone === 'red' || a.seenBy).map((a) => a.token),
};

const panels = [
  { id: 'triage', en: 'Waiting to see a nurse', ml: 'നഴ്സിനെ കാണാൻ' },
  { id: 'yellow', en: 'Yellow waiting', ml: `${zones.yellow.labelMl} · കാത്തിരിപ്പ്` },
  { id: 'green', en: 'Green waiting', ml: `${zones.green.labelMl} · കാത്തിരിപ്പ്` },
];
const area = { yellow: { en: 'Yellow area', ml: 'മഞ്ഞ വിഭാഗം' }, green: { en: 'Green area', ml: 'പച്ച വിഭാഗം' } };

// Both languages, stacked, in the site's order. Malayalam is set the same weight and slightly larger.
function bi(en, ml, { ml1st, enCls = '', mlCls = '' }) {
  const e = html`<span class="block ${enCls}">${en}</span>`;
  const m = html`<span lang="ml" class="block ${mlCls}">${ml}</span>`;
  return ml1st ? html`${m}${e}` : html`${e}${m}`;
}
const inline = (en, ml, ml1st) => (ml1st ? html`<span lang="ml">${ml}</span> · ${en}` : html`${en} · <span lang="ml">${ml}</span>`);

const tokenText = (t) => (t.includes('-') ? html`<span class="text-[0.42em]">${t.split('-')[0]}-</span>${t.split('-')[1]}` : t);

function pager(page) {
  return page ? html`<p class="num text-[3.6vh] font-semibold leading-none whitespace-nowrap" aria-label="Page ${page[0]} of ${page[1]}, next page in 15 seconds">${page[0]} / ${page[1]} →</p>` : '';
}

function panel(p, { list, page, stale, ml1st }) {
  const z = zones[p.id];
  const title = bi(p.en, p.ml, { ml1st, enCls: 'text-[3.2vh]', mlCls: 'text-[3.4vh]' });
  return html`<section class="display-panel min-w-0" data-panel="${p.id}" aria-label="${p.en}">
    <header class="flex items-start justify-between gap-[1vw] mb-[1.2vh]">
      <h2 class="font-semibold leading-[1.2] ${z ? 'zone-text !items-start' : ''}" ${z ? html`data-zone="${p.id}"` : ''}>${z ? icon(z.icon, '!w-[3.2vh] !h-[3.2vh] mt-[0.4vh]') : ''}<span>${title}</span></h2>
      ${pager(page)}
    </header>
    ${list.length ? html`<ol class="grid grid-cols-2 gap-x-[2vw] gap-y-[1.5vh]">${list.slice(0, PER_PAGE).map((t) => html`<li class="display-token" data-token data-stale="${Boolean(stale)}">${tokenText(t)}</li>`)}</ol>`
    : html`<p class="text-[3.4vh] text-muted-foreground">${inline('None', 'ആരുമില്ല', ml1st)}</p>`}
  </section>`;
}

function call(c, ml1st) {
  return html`<div class="flex items-center gap-[2vw] min-w-0" data-call="${c.area}">
    <p class="display-call-token" data-token>${c.token}</p>
    <div class="min-w-0 space-y-[1vh]">
      <p class="zone-text !items-start font-semibold leading-[1.2]" data-zone="${c.area}">${icon(zones[c.area].icon, '!w-[3.8vh] !h-[3.8vh] mt-[0.4vh]')}<span>${bi(area[c.area].en, area[c.area].ml, { ml1st, enCls: 'text-[3.8vh]', mlCls: 'text-[4vh]' })}</span></p>
      ${c.again ? html`<p class="display-again font-semibold text-[3.6vh] leading-[1.2] whitespace-nowrap">${icon('refresh', '!w-[3.4vh] !h-[3.4vh]')}${inline('Again', 'വീണ്ടും', ml1st)}</p>` : ''}
    </div>
  </div>`;
}

function banner({ calls = [], fresh = false, offline = false, ml1st, status = '' }) {
  const label = ml1st
    ? html`<span lang="ml" class="text-[3.8vh]">ഇപ്പോൾ വിളിക്കുന്നു</span> · <span class="text-[3.6vh]">Now calling</span>`
    : html`<span class="text-[3.6vh]">Now calling</span> · <span lang="ml" class="text-[3.8vh]">ഇപ്പോൾ വിളിക്കുന്നു</span>`;
  let body;
  if (offline) {
    body = html`<div class="text-[3.6vh] font-semibold leading-snug">${bi('Not live since 10:39: calls paused. Staff will call you in person.', '10:39 മുതൽ ലൈവ് അല്ല: വിളി നിർത്തിവച്ചു. ജീവനക്കാർ നേരിട്ട് വിളിക്കും.', { ml1st, mlCls: 'text-[3.8vh]' })}</div>`;
  } else if (!calls.length) {
    body = html`<div class="text-[3.6vh] text-muted-foreground leading-snug">${bi('Your token will be called here.', 'നിങ്ങളുടെ ടോക്കൺ ഇവിടെ വിളിക്കും.', { ml1st, mlCls: 'text-[3.8vh]' })}</div>`;
  } else {
    body = html`<div class="grid gap-[3vw] w-full" style="grid-template-columns:repeat(${MAX_CALLS},minmax(0,1fr))">${calls.slice(0, MAX_CALLS).map((c) => call(c, ml1st))}</div>`;
  }
  return html`<section class="display-banner" data-active="${calls.length > 0 && !offline}" data-fresh="${fresh}" aria-label="Now calling" aria-live="polite">
    <div class="flex items-baseline justify-between gap-[2vw]">
      <h2 class="font-semibold leading-[1.2] whitespace-nowrap">${label}</h2>
      <p class="flex items-center gap-[1.5vw] text-[2.4vh] whitespace-nowrap display-banner-meta">${status}<span>${site.name} · synthetic demo</span>${offline ? '' : html`<time class="num">${now}</time>`}</p>
    </div>
    <div class="flex-1 min-h-0 flex items-center">${body}</div>
  </section>`;
}

function withDoctor({ list, page, stale, ml1st }) {
  return html`<section class="flex items-center gap-[2vw] border-t border-border pt-[1.2vh]" aria-label="With doctor">
    <h2 class="font-semibold leading-[1.2] shrink-0">${bi('With doctor', 'ഡോക്ടറുടെ അടുത്ത്', { ml1st, enCls: 'text-[3.2vh]', mlCls: 'text-[3.4vh]' })}</h2>
    ${list.length ? html`<ol class="flex gap-[2.4vw] flex-1 min-w-0 overflow-hidden">${list.slice(0, 6).map((t) => html`<li class="display-token-sm" data-token data-stale="${Boolean(stale)}">${tokenText(t)}</li>`)}</ol>`
    : html`<p class="flex-1 text-[3.4vh] text-muted-foreground">${inline('None', 'ആരുമില്ല', ml1st)}</p>`}
    ${pager(page)}
  </section>`;
}

const safety = (ml1st) => inline('Feeling worse while you wait? Tell a staff member now.', 'അസുഖം കൂടിയാൽ ഉടൻ ജീവനക്കാരെ അറിയിക്കുക.', ml1st);

// The board states carry site and clock in the banner; the other states keep a slim top bar.
function frame(body, { status = '', offsetClass = 'pt-[1.8vh]', ml1st = false, topBar = true } = {}) {
  return html`<h1 class="sr-only">Waiting-room token display</h1><div class="h-screen flex flex-col px-[3vw] ${offsetClass} pb-[1.5vh] overflow-hidden">
    ${topBar ? html`<div class="flex items-baseline justify-between text-[2.6vh] text-muted-foreground mb-[1.5vh]">
      <p><span class="text-foreground font-semibold">${site.unit}</span> · <span lang="ml">അത്യാഹിത വിഭാഗം</span> · ${site.name} · synthetic demo</p>
      <p class="flex items-center gap-6">${status}<time class="num text-foreground">${now}</time></p>
    </div>` : ''}
    <main class="flex-1 min-h-0 flex flex-col gap-[1.6vh]">${body}</main>
    <footer class="flex items-baseline justify-between gap-[2vw] mt-[1vh]">
      <p class="text-[3vh] font-semibold whitespace-nowrap">${safety(ml1st)}</p>
    </footer>
  </div>`;
}

function board({ calls = [], fresh = false, offline = false, ml1st = false, override = {}, status = '' } = {}) {
  // A token leaves its panel only once it is on the banner; a call waiting for a slot stays listed.
  const called = new Set(calls.slice(0, MAX_CALLS).map((c) => c.token));
  const get = (id) => override[id] ?? { list: lists[id].filter((t) => !called.has(t)) };
  return html`${banner({ calls, fresh, offline, ml1st, status })}
    <div class="grid grid-cols-3 gap-[2vw] flex-1 min-h-0">${panels.map((p) => panel(p, { ...get(p.id), stale: offline, ml1st }))}</div>
    ${withDoctor({ ...get('doctor'), stale: offline, ml1st })}`;
}

function message(en, ml, { sub = '', subMl = '', staff = '' } = {}) {
  return html`<div class="h-full flex flex-col items-center justify-center text-center gap-[2vh]">
    <p class="text-[6vh] font-semibold">${en}</p><p lang="ml" class="text-[6.4vh] font-semibold">${ml}</p>
    ${sub ? html`<p class="text-[3.6vh] mt-[2vh]">${sub}</p><p lang="ml" class="text-[3.8vh]">${subMl}</p>` : ''}
    ${staff ? html`<p class="text-[2.2vh] text-muted-foreground mt-[4vh] max-w-[70vw]">Staff: ${staff}</p>` : ''}</div>`;
}

export function render(ctx) {
  const s = ctx.state;
  const yellowCall = { token: '038', area: 'yellow' };
  const onBoard = (o = {}, f = {}) => frame(board(o), { ...f, ml1st: o.ml1st, topBar: false });
  // Burn-in guard: the whole layout drifts a little every few minutes; panel order never changes.
  if (s === 'shifted') return onBoard({}, { offsetClass: 'pt-[3vh] !pl-[4.5vw] !pr-[1.5vw]' });
  // "call" and "recall" show the first 4 s after the tap (banner lit); "busy" shows the steady look.
  if (s === 'call') return onBoard({ calls: [yellowCall], fresh: true });
  if (s === 'recall') return onBoard({ calls: [{ ...yellowCall, again: true }], fresh: true });
  if (s === 'ml-first') return onBoard({ calls: [yellowCall], ml1st: true });
  if (s === 'busy') {
    return onBoard({
      calls: [{ token: '041', area: 'yellow' }, { token: '034', area: 'green', again: true }],
      override: {
        triage: { list: ['053', '055', '058', '061', 'D1-07', 'D1-08'] },
        yellow: { list: ['038', '046', '049', '052', '056', '059', '062', '064'], page: [1, 2] },
        green: { list: ['037', '040', '042', '045', '048', '051', '054', '057'], page: [1, 3] },
        doctor: { list: ['029', '031', '033', '035', '036', '039', '043', '044'], page: [1, 2] },
      },
    });
  }
  if (s === 'offline') {
    // Clock hidden and tokens dimmed so the last list can't pass for a live one.
    return onBoard({ offline: true, status: html`<span class="status-chip !text-[2.4vh]" data-status="offline">${icon('offline')}Not live · <span lang="ml">ലൈവ് അല്ല</span></span>` });
  }
  // Nobody waiting: panels say None; the banner and With doctor stay (a Red relative still finds their token).
  if (s === 'empty') return onBoard({ override: { triage: { list: [] }, yellow: { list: [] }, green: { list: [] } } });
  if (s === 'loading') {
    return frame(html`<div class="skeleton h-[24vh]" aria-hidden="true"></div><div class="grid grid-cols-3 gap-[2vw] flex-1" aria-hidden="true">${panels.map(() => html`<div class="space-y-[3vh]"><div class="skeleton h-[7vh] w-2/3"></div><div class="skeleton h-[12vh]"></div><div class="skeleton h-[12vh]"></div></div>`)}</div><p class="sr-only" role="status">Loading tokens…</p>`);
  }
  if (s === 'cold-start') {
    return frame(message('Starting up…', 'ആരംഭിക്കുന്നു…', { sub: 'Tokens appear in about a minute.', subMl: 'ഏകദേശം ഒരു മിനിറ്റിനുള്ളിൽ ടോക്കണുകൾ കാണാം.' }),
      { status: html`<span class="status-chip !text-[2.4vh]" data-status="connecting">${icon('sync')}Connecting · <span lang="ml">ബന്ധിപ്പിക്കുന്നു</span></span>` });
  }
  if (s === 'error') {
    return frame(message('Token display unavailable', 'ടോക്കൺ ഡിസ്‌പ്ലേ ലഭ്യമല്ല', {
      sub: 'Staff will call you in person. Please ask at the desk.', subMl: 'ജീവനക്കാർ നേരിട്ട് വിളിക്കും. ഡെസ്കിൽ ചോദിക്കുക.',
      staff: 'restart the display player; if it persists, call the system admin (code D-503).',
    }));
  }
  if (s === 'denied') {
    return frame(html`<div class="h-full flex flex-col items-center justify-center text-center gap-[2.5vh]">
      <p class="text-[3.6vh]">This display isn't paired to a site</p><p lang="ml" class="text-[3.8vh] -mt-[1.5vh]">ഈ ഡിസ്‌പ്ലേ ഇതുവരെ ബന്ധിപ്പിച്ചിട്ടില്ല</p>
      <p class="text-[3vh] text-muted-foreground">Pairing code</p><p class="num font-semibold tracking-[0.15em] text-[12vh] leading-none">482 913</p>
      <p class="text-[2.4vh] text-muted-foreground max-w-[60vw]">Staff: the system admin enters this code on their screen to show this ED's tokens here. The display never shows names or clinical details.</p></div>`);
  }
  return onBoard();
}

export function mount() {
  document.documentElement.style.background = 'var(--background)';
}
