// S2 Registration desk: keyboard-first, search focused, Enter registers and prints the token.
import { html, raw, icon, alert, errorState, emptyState, loadingLabel, skeletonRows, kbd, zoneBadge } from '../ui.js';
import { shell } from '../shell.js';
import { code128Svg } from '../code128.js';
import { searchResults, recentRegistrations, staff, site } from '../data.js';

const deo = staff.deo;

function searchBox(value = '') {
  return html`<div><label class="label text-base" for="q">Search name, UHID or phone</label>
    <div class="relative"><span class="absolute left-3 top-1/2 -translate-y-1/2 text-muted-foreground">${icon('search', 'w-5 h-5')}</span>
    <input id="q" class="input text-lg pl-10 !min-h-12" value="${value}" placeholder="e.g. Meera, or SYN-0417-2291" autofocus></div>
    <p class="hint mt-1">Partial names and phones search this hospital only. Other hospitals: exact UHID or full phone.</p></div>`;
}

function actions() {
  return html`<div class="flex flex-wrap gap-2">
    <button class="btn btn-primary">${icon('plus')}New patient ${kbd('F2')}</button>
    <button class="btn btn-outline">Unknown patient ${kbd('F3')}</button>
    <button class="btn btn-outline">Brought dead ${kbd('F4')}</button>
  </div>`;
}

function recent(list = recentRegistrations) {
  return html`<section class="panel h-full flex flex-col min-h-0" aria-labelledby="recent-title">
    <div class="panel-head"><h2 id="recent-title" class="panel-title">Registered today</h2><span class="hint">${list.length ? `last ${list.length}` : ''}</span></div>
    ${list.length ? html`<div class="flex-1 min-h-0 overflow-auto" tabindex="0" role="region" aria-label="Registered today"><table class="w-full text-left"><thead class="text-muted-foreground text-xs"><tr><th class="px-3 py-1.5 font-semibold">Token</th><th class="py-1.5 font-semibold">Patient</th><th class="py-1.5 font-semibold">Time</th><th class="py-1.5 pr-3 font-semibold">Status</th></tr></thead>
      <tbody>${list.map((a) => html`<tr class="border-t border-border"><td class="px-3 py-1.5 font-bold num">${a.token}</td><td class="py-1.5">${a.name} <span class="text-muted-foreground">${a.sex} ${a.age}</span></td><td class="py-1.5 num">${a.arrived}</td><td class="py-1.5 pr-3">${zoneBadge(a.zone)}</td></tr>`)}</tbody></table></div>`
    : html`<p class="p-4 text-muted-foreground">No registrations yet today. The first token will be 001.</p>`}
  </section>`;
}

function results({ cross = false, timedOut = false } = {}) {
  if (cross) {
    return html`<section aria-labelledby="res-title" class="space-y-2"><h2 id="res-title" class="font-semibold">No patient with this UHID at ${site.short}</h2>
      <div class="panel p-3 flex items-center gap-4 border-dashed"><span class="inline-flex w-10 h-10 items-center justify-center rounded-full bg-muted">${icon('shield', 'w-5 h-5')}</span>
        <div class="flex-1"><p class="font-semibold">M. K. · F · 20–29 years</p><p class="text-sm text-muted-foreground">Exact UHID match at another hospital in the trial · details hidden until you select</p></div>
        <button class="btn btn-outline">Select and link</button></div>
      <p class="hint">Selecting shows the full record and is recorded in the audit log.</p></section>`;
  }
  return html`<section aria-labelledby="res-title"><h2 id="res-title" class="font-semibold mb-2">${searchResults.length} at ${site.short}${timedOut ? ' (TriageHub only)' : ''}</h2>
    <ul class="panel divide-y divide-border">${searchResults.map((r, i) => html`<li class="flex items-center gap-4 px-3 py-2.5 ${i === 0 ? 'bg-accent' : ''}">
      <div class="flex-1 min-w-0"><p class="font-semibold">${r.name} <span class="text-muted-foreground font-normal">${r.sex} · ${r.age} y</span></p>
        <p class="text-sm text-muted-foreground">UHID ${r.uhid} · last arrival ${r.last}</p></div>
      ${i === 0 ? html`<span class="hint">Open arrival today</span><button class="btn btn-outline">Show arrival</button>` : html`<button class="btn btn-primary">Register arrival ${kbd('Enter')}</button>`}
    </li>`)}</ul></section>`;
}

function chipRow(label, opts, value, id) {
  return html`<div><p class="label" id="${id}">${label}</p><div class="flex flex-wrap gap-1.5" role="radiogroup" aria-labelledby="${id}">${opts.map((o) => html`<button class="chip !min-h-8 text-sm" role="radio" aria-checked="${o === value}">${icon('check', 'check')}${o}</button>`)}</div></div>`;
}

function newArrival({ offline = false } = {}) {
  return html`<section class="panel h-full flex flex-col min-h-0" aria-labelledby="na-title">
    <div class="panel-head"><h2 id="na-title" class="panel-title">New patient</h2><span class="text-sm">Next token <strong class="num text-lg">${offline ? 'D1-07' : '056'}</strong></span></div>
    <form class="flex-1 overflow-auto p-4 space-y-3" onsubmit="return false">
      <div class="grid grid-cols-[1fr_6rem] gap-3"><div><label class="label" for="nm">Name</label><input class="input" id="nm" value="Sajan G"></div>
        <div><label class="label" for="ag">Age</label><input class="input num" id="ag" inputmode="numeric" value="36"></div></div>
      ${chipRow('Sex', ['Male', 'Female', 'Other'], 'Male', 'l-sex')}
      ${chipRow('Arrived by', ['Walk-in', 'Ambulance (108)', 'Private vehicle', 'Referred'], 'Walk-in', 'l-mode')}
      <div class="grid grid-cols-2 gap-3"><div><label class="label" for="uh">UHID <span class="font-normal text-muted-foreground">(optional)</span></label><input class="input" id="uh" placeholder="Link later if unknown"></div>
        <div><label class="label" for="ph">Phone <span class="font-normal text-muted-foreground">(optional)</span></label><input class="input" id="ph" placeholder="10 digits"></div></div>
      <div><label class="label" for="cc">Main complaint <span class="font-normal text-muted-foreground">(optional)</span></label><input class="input" id="cc" value="Chest discomfort since morning"></div>
    </form>
    <div class="p-4 border-t border-border flex items-center gap-3"><button class="btn btn-primary btn-lg flex-1">${icon('printer')}Register and print token ${kbd('Enter')}</button><button class="btn btn-ghost">Cancel ${kbd('Esc')}</button></div>
  </section>`;
}

function unknownForm() {
  return html`<section class="panel h-full flex flex-col min-h-0" aria-labelledby="uk-title">
    <div class="panel-head"><h2 id="uk-title" class="panel-title">Unknown patient</h2><span class="text-sm">Next token <strong class="num text-lg">056</strong></span></div>
    <form class="flex-1 overflow-auto p-4 space-y-3" onsubmit="return false">
      <p class="text-muted-foreground">For patients who can't give a name. Triage first; link the UHID later.</p>
      ${chipRow('Sex', ['Male', 'Female', 'Not sure'], 'Male', 'l-usex')}
      <div class="grid grid-cols-2 gap-3"><div><label class="label" for="aa">Approximate age</label><input class="input num" id="aa" value="40"></div>
        <div><p class="label">Shown as</p><p class="min-h-8 flex items-center font-semibold">Unknown male ~40</p></div></div>
      <div><label class="label" for="idn">Identifying notes <span class="font-normal text-muted-foreground">(kept on the record, never on the display)</span></label><input class="input" id="idn" value="Blue shirt, brought by police from NH bypass"></div>
      ${chipRow('Arrived by', ['Walk-in', 'Ambulance (108)', 'Police', 'Bystander'], 'Police', 'l-umode')}
    </form>
    <div class="p-4 border-t border-border"><button class="btn btn-primary btn-lg btn-block">${icon('printer')}Register unknown patient ${kbd('Enter')}</button></div>
  </section>`;
}

export function slip({ token = '056', scale = 1 } = {}) {
  return html`<div data-slip class="bg-white text-black font-sans" style="width:80mm;padding:4mm 4mm 5mm;${scale !== 1 ? `zoom:${scale}` : ''}">
    <p class="text-center font-semibold leading-tight" style="font-size:12px">${site.name}</p>
    <p class="text-center leading-tight" style="font-size:11px">Emergency · <span lang="ml">അത്യാഹിത വിഭാഗം</span></p>
    <p class="text-center mt-2 font-semibold" style="font-size:13px">Token · <span lang="ml">ടോക്കൺ</span></p>
    <p data-token class="text-center font-bold num leading-none" style="font-size:88px;letter-spacing:-0.02em">${token}</p>
    <p class="text-center num mt-1" style="font-size:13px"><strong>S. G. · M · 36</strong></p>
    <p class="text-center num" style="font-size:12px">25 Oct 2026 · 10:42</p>
    <div class="flex justify-center mt-2">${raw(code128Svg(`TVM-${token}-A7K3`, { module: 1.6, height: 44 }))}</div>
    <p class="text-center num" style="font-size:10px">TVM-${token}-A7K3</p>
    <p class="text-center mt-2 leading-snug" style="font-size:11px">Keep this slip. Show it at triage.<br><span lang="ml">ഈ സ്ലിപ്പ് സൂക്ഷിക്കുക. ട്രയാജിൽ കാണിക്കുക.</span></p>
  </div>`;
}

function registered() {
  return html`<section class="panel h-full flex flex-col min-h-0" aria-labelledby="ok-title">
    <div class="panel-head"><h2 id="ok-title" class="panel-title flex items-center gap-2">${icon('check', 'w-5 h-5')}Registered and sent to print</h2><span class="hint">10:42</span></div>
    <div class="flex-1 overflow-auto p-4 grid grid-cols-[auto_1fr] gap-5 items-start">
      <div class="border border-border rounded shadow-sm">${slip({ scale: 0.75 })}</div>
      <div class="space-y-3"><p class="text-sm text-muted-foreground">Token</p><p class="text-6xl font-bold num -mt-2">056</p>
        <p class="text-lg font-semibold">Sajan G <span class="text-muted-foreground font-normal">M · 36 y</span></p>
        <p class="text-muted-foreground">On the nurse's list and the waiting-room display now.</p>
        <div class="flex flex-col gap-2 pt-2"><button class="btn btn-outline">${icon('printer')}Print again</button><button class="btn btn-primary">Next patient ${kbd('Esc')}</button></div></div>
    </div>
  </section>`;
}

function broughtDead() {
  return html`<div class="backdrop z-30"></div><div class="dialog z-40 w-[34rem] p-6" role="dialog" aria-modal="true" aria-labelledby="bd-title">
    <h2 id="bd-title" class="text-xl">Flag brought dead, awaiting doctor</h2>
    <p class="mt-2">Registers the arrival with no zone and alerts the doctor on duty. Only a doctor can record the death; that sets the zone to Black.</p>
    <div class="mt-4 grid grid-cols-2 gap-3"><div><label class="label" for="bdn">Name, if known</label><input class="input" id="bdn" placeholder="Leave blank if unknown"></div><div><label class="label" for="bda">Approximate age</label><input class="input" id="bda" value="25"></div></div>
    <div class="mt-6 flex gap-3 justify-end"><button class="btn btn-outline">Cancel ${kbd('Esc')}</button><button class="btn btn-primary">Register and alert doctor</button></div>
  </div>`;
}

function deskLayout(left, right) {
  return html`<div class="h-full grid grid-cols-[minmax(0,1fr)_30rem] grid-rows-[minmax(0,1fr)] gap-4 p-4">
    <div class="min-h-0 flex flex-col gap-4">${left}</div><div class="min-h-0">${right}</div></div>`;
}

const below = (list) => html`<div class="flex-1 min-h-0">${recent(list)}</div>`;

function keyLegend() {
  return html`<p class="hint flex flex-wrap gap-x-4 gap-y-1 mt-auto">${kbd('/')} search ${kbd('↑')}${kbd('↓')} choose ${kbd('Enter')} register ${kbd('F2')} new ${kbd('F3')} unknown ${kbd('F4')} brought dead ${kbd('Esc')} clear</p>`;
}

export function render(ctx) {
  const s = ctx.state;
  let main;
  const left = (extra = '', q = '') => html`<div class="panel p-4 space-y-3">${searchBox(q)}${actions()}</div>${extra}${keyLegend()}`;
  if (s === 'slip') {
    main = html`<div class="h-full overflow-auto bg-muted flex flex-col items-center gap-4 py-8">
      <p class="text-muted-foreground">Print preview · 80 mm receipt paper</p>
      <div class="shadow-lg">${slip()}</div>
      <div class="flex gap-3"><button class="btn btn-primary">${icon('printer')}Print ${kbd('Ctrl')} ${kbd('P')}</button><button class="btn btn-outline">Close</button></div>
      <p class="hint max-w-md text-center">Printed through the receipt printer's Windows driver. Malayalam is drawn by the driver, not the printer's character set.</p></div>`;
  } else if (s === 'loading') main = html`${deskLayout(html`<div class="panel p-4 space-y-3"><div class="skeleton h-12"></div><div class="skeleton h-8 w-1/2"></div></div><div class="panel p-4">${skeletonRows(6)}</div>`, html`<div class="panel p-4 h-full">${skeletonRows(10, 'grid-cols-[3rem_1fr_3rem_4rem]')}</div>`)}${loadingLabel('registration')}`;
  else if (s === 'empty') main = deskLayout(left(), recent([]));
  else if (s === 'results') main = deskLayout(left(results(), 'Meera'), recent());
  else if (s === 'cross-site') main = deskLayout(left(results({ cross: true }), 'SYN-0388-0042'), recent());
  else if (s === 'new-arrival') main = deskLayout(left(html`<p class="text-muted-foreground px-1">No match for "Sajan G" at ${site.short}. Registering as a new patient.</p>${below()}`, 'Sajan G'), newArrival());
  else if (s === 'registered') main = deskLayout(left(below([{ token: '056', name: 'Sajan G', sex: 'M', age: 36, arrived: '10:42', zone: null }, ...recentRegistrations.slice(0, 6)])), registered());
  else if (s === 'unknown') main = deskLayout(left(below()), unknownForm());
  else if (s === 'brought-dead') main = html`${deskLayout(left(), recent())}${broughtDead()}`;
  else if (s === 'offline') {
    ctx.dataAge = '4 min';
    main = deskLayout(left(alert('warning', 'Offline: tokens come from this desk\'s own series (D1-07, D1-08…)', 'Search covers patients this desk has already seen. Slips print as usual; the server keeps these tokens when it syncs.'), 'Sajan G'), newArrival({ offline: true }));
  } else if (s === 'error') {
    main = deskLayout(left(html`${alert('warning', 'eHealth lookup didn\'t answer within 2 seconds', 'Showing TriageHub matches only. Register as usual; you can link the UHID later from the arrival.', html`<button class="btn btn-outline btn-sm">${icon('refresh')}Retry</button>`)}${results({ timedOut: true })}`, 'Meera'), recent());
  } else main = deskLayout(left(), recent());
  ctx.lockOptions = { people: [deo, { name: 'Ravi P', role: 'DEO', since: '09:10' }], device: 'Registration desk 1', idle: '5 min' };
  return shell(ctx, { title: 'Registration', user: deo, main, denied: { role: 'ED doctor (Dr Nikhil S)', screen: 'registration', next: 'Registration is done by the data entry operator at the desk.' } });
}
