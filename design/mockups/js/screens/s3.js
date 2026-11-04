// S3 Triage form. Follows the G.O. 998/2020 Triage Format order: airway, breathing, circulation,
// disability, complaints, trauma, mechanism. Suggested zone shows the rule(s) that fired (ADR 0007);
// a confirm-patient step runs before save (hazard H8, review S23). Direction D (ADR 0019): temperature in °F
// by default with a per-entry °C switch and a unit-slip question (§9, H25); GRBS in mg/dL; an explicit
// "No pulse" finding with AVPU U shows the brought-dead marker instead of a zone (§12, H24).
import { html, icon, zoneBadge, zoneText, alert, errorState, statusChip, loadingLabel } from '../ui.js';
import { shell } from '../shell.js';
import { retriageList, listSkeleton, twoPane, nurse, tabletDenied } from './s4.js';
import { arrivals } from '../data.js';
import { zoneChip, deadMarker } from '../board.js';

const patient = arrivals.find((a) => a.token === '047');

// Form lists, wording as printed on the G.O. form (docs/sources/go-998-triage-format.md).
const medical = {
  red: ['Chest Pain', 'Altered Sensorium', 'Stroke (FAST)', 'Poisoning with unstable Signs', 'Active Seizure', 'H/o Syncope', 'Hanging/ Drowning/ Electrocution', 'Heat Stroke', 'Snake / Scorpion Bite', 'Amenorrhoea with Bleeding PV', 'Active Bleed', 'High Grade Fever with Delirium', 'Pallor with Oedema / Breathlessness', 'Burns of Special areas'],
  yellow: ['Post-ictal Stage', 'Acute Pain Abdomen/ Gastroenteritis', 'Fever with Headache/chest-pain/Jaundice', 'Fever with Immunosuppression', 'Drug Overdose', 'Poisoning with stable vital signs', 'Headache', 'Vertigo', 'Obstipation / Constipation', 'Retention of Urine', 'Painful Bleeding PR', 'Painful swelling / Ulcers', 'Pallor or Known Anaemia for Transfusion', 'Painful Neck/Back/Joint', 'Agitated Patient', 'Red Eye', 'Bullous Skin Lesions', 'Animal Bite'],
  green: ['Fever', 'Minor symptoms of existing illness', 'Minor symptoms & Low risk Conditions (Cough, Cold, etc)', 'For Medicolegal Examination or Fitness', 'Urticaria or Skin Rash'],
};
const injuries = {
  red: ['Stab wound or penetrating injury', 'Major Vascular Injury', 'Open Fractures except Hand & Foot', 'Two or more Long bone fractures', 'Pelvic fracture', 'Flail Chest / Paradoxical Respiration', 'S/c Emphysema or Seat Belt Mark', 'Visible Neck Swelling', 'Multiple Injuries', 'Suspected Sexual Assault'],
  yellow: ['Open/closed fractures of Hand & Foot', 'Isolated Long Bone Fracture', 'Minor Head Injury'],
  green: ['Abrasions & Lacerations', 'Contusions & Bruises', 'Isolated fracture of small bones of Hand & Foot'],
};
const mechanism = {
  red: ['Stuck between 2 Heavy Vehicles', 'Roll Over injury', 'Railway Track Injury', 'Co-Passenger Death', 'Ejection', 'Prolonged Extrication', 'Steering Wheel Injury'],
  yellow: ['Suspected Child or Elderly Abuse', 'Stable spine injury (Any)', 'Pregnancy with Injury'],
};

const empty = { airway: null, stridor: null, rr: null, spo2: null, pr: null, sbp: null, dbp: null, avpu: null, gcs: null, cspine: null, sbc: null, glucose: null, temp: null, tempUnit: 'F', noPulse: false, pain: null, pregnant: null, ticks: [] };
const filled = { airway: 'Patent', stridor: 'No', rr: 26, spo2: 91, pr: 118, sbp: 104, dbp: 68, avpu: 'A', gcs: null, cspine: 'No', sbc: null, glucose: 110, temp: 99.3, tempUnit: 'F', noPulse: false, pain: 3, pregnant: 'No', ticks: ['H/o Syncope'] };
const partial = { ...filled, rr: 20, spo2: null, pr: 92, sbp: null, dbp: null, ticks: [] };
const unitSlip = { ...filled, temp: 37.4 };
const pulseless = { ...empty, airway: 'Obstructed', avpu: 'U', noPulse: true };
const pulselessPatient = { token: '070', name: 'Unknown male ~70', sex: 'M', age: 70, complaint: 'Collapsed at the bus stand, brought by the public', arrived: '10:41', waiting: 1 };
const fired = { rr: 'RR > 24', spo2: 'SpO2 < 95%', pr: 'PR > 100' };

function chipGroup(label, options, value, { id }) {
  return html`<div><p class="label" id="${id}">${label}</p><div class="flex flex-wrap gap-2" role="radiogroup" aria-labelledby="${id}">
    ${options.map((o) => html`<button class="chip" role="radio" aria-checked="${value === o}">${icon('check', 'check')}${o}</button>`)}</div></div>`;
}

function vital(label, unit, value, { firedRule, expanded, gap, missing } = {}) {
  return html`<button class="vital" aria-haspopup="dialog" ${expanded ? html`aria-expanded="true"` : ''} ${firedRule ? html`data-fired="true"` : ''} ${missing ? html`data-missing="true"` : ''}>
    <span class="v-label">${label}${gap ? ' · gap fill' : ''}</span>
    <span>${value == null ? html`<span class="v-empty">${missing ? html`<span class="font-semibold text-alert-warning-fg">Needed</span>` : 'Tap to enter'}</span>` : html`<span class="v-value">${value}</span><span class="v-unit">${unit}</span>`}
    ${firedRule ? html`<span class="v-fired flex mt-0.5">${icon('triangle')}Red · ${firedRule}</span>` : ''}</span>
  </button>`;
}

// Temperature: °F by default, °C per entry; the unit is stored with the reading and never auto-converted.
function temperature(v, { slip } = {}) {
  const u = v.tempUnit;
  return html`<div id="temp-field" class="${slip ? 'col-span-3 flex gap-3 items-stretch' : ''}"><div class="flex flex-col gap-1.5">${vital('Temperature', `°${u}`, v.temp, { missing: slip })}
    <div class="seg self-start" role="radiogroup" aria-label="Temperature unit">${['F', 'C'].map((x) => html`<button class="seg-b" role="radio" aria-checked="${u === x}">°${x}</button>`)}</div></div>
    ${slip ? html`<div class="alert flex-1" data-tone="warning" role="alert">${icon('alert')}<div class="flex-1"><p class="alert-title">${v.temp} °F? Did you mean ${v.temp} °C?</p>
      <p class="mt-0.5">${v.temp} °F isn't a living body temperature; ${v.temp} °C is. Pick one: nothing is converted for you.</p>
      <div class="mt-2 flex gap-2"><button class="btn btn-primary">Yes, ${v.temp} °C</button><button class="btn btn-outline">Re-enter in °F</button></div></div></div>` : ''}</div>`;
}

// Pulse: a number, or the explicit finding "No pulse" (a blank pulse never counts as no pulse, H24).
function pulse(v, firedRule) {
  return html`<div class="flex flex-col gap-1.5">${v.noPulse ? html`<button class="vital" aria-haspopup="dialog"><span class="v-label">Pulse</span><span><span class="v-value">No pulse</span></span></button>` : vital('Pulse', '/min', v.pr, { firedRule })}
    <button class="chip text-sm self-start" aria-pressed="${v.noPulse}">${icon('check', 'check')}No pulse felt</button></div>`;
}

function tickList(title, lists, ticks, id, extra = '') {
  return html`<fieldset class="space-y-3" id="sec-${id}"><legend class="text-lg font-semibold mb-2">${title}</legend>${extra}
    ${Object.entries(lists).map(([z, items]) => html`<div><p class="mb-1.5 text-sm font-semibold">${zoneText(z, `${z[0].toUpperCase()}${z.slice(1)} list`)}</p>
      <div class="flex flex-wrap gap-2" role="group" aria-label="${title}, ${z} list">${items.map((it) => html`<button class="chip text-sm" aria-pressed="${ticks.includes(it)}">${icon('check', 'check')}${it}</button>`)}</div></div>`)}
  </fieldset>`;
}

function formBody(ctx, v, { keypadFor } = {}) {
  const f = (k) => (ctx.showFired && fired[k] && v[k] != null ? fired[k] : null);
  const m = (k) => ctx.state === 'incomplete' && v[k] == null && ['spo2', 'sbp', 'dbp'].includes(k);
  return html`<div class="space-y-8">
    <section aria-labelledby="sec-ab" class="space-y-4"><h3 id="sec-ab" class="text-lg">Airway and breathing</h3>
      <div class="grid grid-cols-2 gap-6">${chipGroup('Airway', ['Patent', 'Threatened', 'Obstructed'], v.airway, { id: 'l-airway' })}${chipGroup('Noisy breathing / stridor', ['No', 'Yes'], v.stridor, { id: 'l-stridor' })}</div>
      <div class="grid grid-cols-4 gap-3">${vital('Resp. rate', '/min', v.rr, { firedRule: f('rr'), expanded: keypadFor === 'rr' })}${vital('SpO2', '%', v.spo2, { firedRule: f('spo2'), missing: m('spo2') })}</div>
    </section>
    <section aria-labelledby="sec-c" class="space-y-4"><h3 id="sec-c" class="text-lg">Circulation</h3>
      <div class="grid grid-cols-4 gap-3 items-start">${pulse(v, f('pr'))}${vital('Systolic BP', 'mmHg', v.sbp, { missing: m('sbp') })}${vital('Diastolic BP', 'mmHg', v.dbp, { missing: m('dbp') })}</div>
    </section>
    <section aria-labelledby="sec-d" class="space-y-4"><h3 id="sec-d" class="text-lg">Disability</h3>
      <div class="grid grid-cols-2 gap-6">${chipGroup('AVPU', ['A', 'V', 'P', 'U'], v.avpu, { id: 'l-avpu' })}${chipGroup('Cervical spine injury', ['No', 'Yes'], v.cspine, { id: 'l-cspine' })}</div>
      <div class="grid grid-cols-4 gap-3">${vital('GCS (optional)', '/15', v.gcs)}${vital('Single breath count', '', v.sbc)}${vital('GRBS', 'mg/dL', v.glucose, { gap: true })}</div>
    </section>
    ${tickList('Medical complaints', medical, v.ticks, 'm', html`<div class="grid grid-cols-4 gap-3">${vital('Burn', '% BSA', null)}</div>`)}
    ${tickList('Trauma: injuries identified', injuries, v.ticks, 'i')}
    <fieldset class="space-y-3" id="sec-mech"><legend class="text-lg font-semibold mb-2">Mechanism of injury</legend>
      <div class="grid grid-cols-4 gap-3">${vital('Fall: stairs', 'stairs', null)}${vital('Fall: × own height', '×', null)}</div>
      ${Object.entries(mechanism).map(([z, items]) => html`<div><p class="mb-1.5 text-sm font-semibold">${zoneText(z, `${z[0].toUpperCase()}${z.slice(1)} list`)}</p>
        <div class="flex flex-wrap gap-2" role="group" aria-label="Mechanism, ${z} list">${items.map((it) => html`<button class="chip text-sm" aria-pressed="false">${icon('check', 'check')}${it}</button>`)}</div></div>`)}
    </fieldset>
    <section aria-labelledby="sec-p" class="space-y-4"><h3 id="sec-p" class="text-lg">Patient factors and other readings</h3>
      <div class="grid grid-cols-2 gap-6">${chipGroup('Pregnant', ['No', 'Yes', 'Not applicable'], v.pregnant, { id: 'l-preg' })}
        <div><p class="label">Age (from registration)</p><p class="min-h-12 flex items-center"><strong class="text-lg num">${patient.age} years</strong><span class="text-muted-foreground ml-2">adult rules</span></p></div></div>
      <div class="grid grid-cols-4 gap-3">${temperature(v, { slip: ctx.state === 'unit-slip' })}${vital('Pain (0–10)', '', v.pain)}</div>
    </section>
  </div>`;
}

function identity(p = patient, { retriage } = {}) {
  return html`<div class="flex items-center gap-4 px-6 py-3 bg-card border-b border-border">
    <span class="text-4xl font-bold num" data-identity="token">${p.token}</span>
    <div class="min-w-0 flex-1"><p class="text-lg font-semibold truncate">${p.name} <span class="text-muted-foreground font-normal">· ${p.sex === 'F' ? 'Female' : 'Male'} · ${p.age} y</span></p>
      <p class="text-muted-foreground text-sm">${p.complaint} · arrived ${p.arrived} · waiting ${p.waiting} min · ${retriage ?? 'first triage'}</p></div>
    <button class="btn btn-outline">${icon('scan')}Check wristband</button>
  </div>`;
}

function sectionNav() {
  const items = [['Airway', 'ab'], ['Circulation', 'c'], ['Disability', 'd'], ['Complaints', 'm'], ['Injuries', 'i'], ['Mechanism', 'mech'], ['Other readings', 'p']];
  return html`<nav class="flex gap-1 px-4 py-1 border-b border-border bg-card overflow-x-auto" aria-label="Form sections">${items.map(([t, id], i) => html`<a href="#sec-${id}" class="btn btn-ghost text-sm min-h-12" ${i === 0 ? html`aria-current="location"` : ''}>${t}</a>`)}</nav>`;
}

function decisionBar(kind) {
  if (kind === 'none') {
    return html`<div class="flex items-center gap-4"><span class="zone-badge lg" data-zone="none">No suggestion yet</span>
      <div class="flex-1"><p>Enter airway, breathing, circulation and AVPU to see a suggested zone.</p></div>
      <button class="btn btn-primary btn-lg" aria-disabled="true">Confirm zone</button></div>`;
  }
  if (kind === 'suggested') {
    return html`<div class="flex items-center gap-5"><div><p class="eyebrow">Suggested zone</p><div class="mt-1">${zoneBadge('red', { size: 'xl' })}</div></div>
      <div class="flex-1 min-w-0"><p class="font-semibold">4 findings point to Red</p>
        <ul class="text-sm mt-0.5 grid grid-cols-2 gap-x-4 gap-y-0.5"><li>${zoneText('red', 'SpO2 <95% · 91')}</li><li>${zoneText('red', 'RR < 10 or > 24 · 26')}</li><li>${zoneText('red', 'PR <60 or >100 · 118')}</li><li>${zoneText('red', 'H/o Syncope · ticked')}</li></ul></div>
      <div class="flex flex-col gap-2 shrink-0"><button class="btn btn-primary btn-lg">Confirm ${zoneChip('red')}</button><button class="btn btn-outline">Choose another zone</button></div></div>`;
  }
  if (kind === 'incomplete') {
    return html`<div class="flex items-center gap-5"><div><p class="eyebrow">Suggested zone</p><div class="mt-1">${zoneBadge('incomplete', { size: 'xl' })}</div></div>
      <div class="flex-1 min-w-0"><p class="font-semibold">Missing: SpO2, systolic and diastolic BP <span class="font-normal text-muted-foreground">(highlighted in the form)</span></p><p class="text-sm">No Red or Yellow rule fired. Enter them, or choose the zone yourself (not an override; Green with readings missing asks for a reason).</p></div>
      <div class="flex flex-col gap-2 shrink-0"><button class="btn btn-primary btn-lg">Enter SpO2</button>
      <div class="flex gap-2" role="radiogroup" aria-label="Or choose the zone">${['red', 'yellow', 'green'].map((z) => html`<button class="chip !min-h-12" role="radio" aria-checked="false">${zoneText(z)}</button>`)}</div></div></div>`;
  }
  if (kind === 'no-pulse') {
    return html`<div class="flex items-center gap-5">${deadMarker()}
      <div class="flex-1 min-w-0"><p class="font-semibold">Unresponsive, no pulse: top of the doctor's board now.</p><p class="text-sm">Only a doctor records death (Black) or moves the patient to Red for resuscitation.</p></div>
      <button class="btn btn-primary btn-lg shrink-0">Send to doctor now</button></div>`;
  }
  return '';
}

function overridePanel() {
  return html`<div class="space-y-3">
    <div class="flex items-center gap-3 flex-wrap"><p class="eyebrow">Override</p>${zoneBadge('red', { size: 'lg' })}${icon('chevron', 'w-6 h-6 text-muted-foreground')}${zoneBadge('yellow', { size: 'lg' })}
      <span class="timer" data-timer="due-soon">${icon('arrowDown')}Moving down: under-triage</span>
      <p class="hint ml-auto">Reviewed by the clinical safety team; the suggested Red stays on record.</p></div>
    <div class="flex items-center gap-2 flex-wrap" role="radiogroup" aria-labelledby="l-reason"><p class="label !mb-0 mr-1" id="l-reason">Reason (required)</p>
      ${['Re-measured', 'Known baseline', 'Clinical judgement', 'Other'].map((r, i) => html`<button class="chip" role="radio" aria-checked="${i === 1}">${icon('check', 'check')}${r}</button>`)}</div>
    <div class="flex items-center gap-3"><label class="sr-only" for="why">Note</label><input class="input flex-1" id="why" value="Known COPD; SpO2 90–92, RR 24–26 and PR 110–120 are her usual per old notes">
      <button class="btn btn-primary btn-lg">Save Yellow with reason</button><button class="btn btn-outline btn-lg">Keep Red</button></div>
  </div>`;
}

function keypad() {
  return html`<div class="absolute right-6 top-28 w-80 panel p-4 shadow-xl z-20" role="dialog" aria-modal="false" aria-labelledby="kp-title">
    <div class="flex items-baseline justify-between"><h3 id="kp-title" class="font-semibold">Respiratory rate</h3><span class="hint">/min</span></div>
    <p class="text-5xl font-semibold num mt-2 border-b-2 border-primary pb-1">2<span class="text-muted-foreground">_</span></p>
    <p class="hint mt-2">Form: Red if &lt; 10 or &gt; 24</p>
    <div class="keypad mt-3">${['1', '2', '3', '4', '5', '6', '7', '8', '9'].map((k) => html`<button class="key">${k}</button>`)}
      <button class="key key-action" aria-label="Delete last digit">${icon('backspace', 'w-6 h-6 mx-auto')}</button><button class="key">0</button><button class="key key-action bg-primary text-primary-foreground">Next</button></div>
  </div>`;
}

function confirmPatient() {
  const p = patient;
  return html`<div class="backdrop z-30"></div>
  <div class="dialog z-40 w-[40rem] p-6" role="dialog" aria-modal="true" aria-labelledby="cp-title" aria-describedby="cp-desc">
    <h2 id="cp-title" class="text-xl">Confirm patient before saving</h2>
    <p id="cp-desc" class="text-muted-foreground mt-1">Ask the patient's name and age, and match the token on their slip or wristband.</p>
    <div class="mt-5 grid grid-cols-[auto_1fr] gap-x-6 gap-y-1 items-center panel p-5 bg-muted">
      <span class="text-6xl font-bold num row-span-3" data-identity="token">${p.token}</span>
      <p class="text-2xl font-semibold" data-identity="name">${p.name}</p>
      <p class="text-lg"><span data-identity="sex">${p.sex === 'F' ? 'Female' : 'Male'}</span> · <span data-identity="age">${p.age} years</span></p>
      <p class="text-muted-foreground">Arrived ${p.arrived} · ${p.complaint}</p>
    </div>
    <div class="mt-5 flex items-center gap-3"><p class="font-semibold">Saving as</p>${zoneBadge('red', { size: 'lg' })}<button class="btn btn-ghost ml-auto">${icon('scan')}Scan wristband instead</button></div>
    <div class="mt-6 grid grid-cols-2 gap-3">
      <button class="btn btn-outline btn-lg">No, wrong patient</button>
      <button class="btn btn-primary btn-lg">Yes, save triage · Red</button>
    </div>
    <p class="hint mt-3">"No" keeps the readings as an unsaved draft and asks you to scan the right slip; nothing is saved to token ${p.token}.</p>
  </div>`;
}

function formPane(ctx, { values, bar, keypadFor, overlay = '', top = '', retriage, who = patient }) {
  return html`<div class="h-full flex flex-col">
    ${top}
    ${identity(who, { retriage })}
    ${sectionNav()}
    <div class="flex-1 min-h-0 overflow-auto px-6 py-6" tabindex="0" role="region" aria-label="Triage form">${formBody(ctx, values, { keypadFor })}</div>
    <div class="border-t-2 border-border bg-card px-6 py-4">${bar}</div>
    ${overlay}
  </div>`;
}

function stub() {
  return html`<div class="h-full overflow-auto p-8"><div class="max-w-2xl panel p-6">
    <p class="eyebrow">Scanned slip</p><p class="text-5xl font-bold num mt-1">058</p>
    <h2 class="text-xl mt-4">Token 058 isn't on this tablet yet</h2>
    <p class="mt-1">The desk registered it while this tablet was offline. Triage now: the tablet keeps a linked record and the server joins it to the desk's arrival (same site, day and token) when it syncs.</p>
    <div class="grid grid-cols-2 gap-6 mt-6">${chipGroup('Sex', ['Female', 'Male', 'Other'], null, { id: 'l-sx' })}${chipGroup('Age band (required: picks child or adult rules)', ['Child < 18', 'Adult 18–64', '65 and over'], null, { id: 'l-ab' })}</div>
    <div class="mt-6 flex gap-3"><button class="btn btn-primary btn-lg" aria-disabled="true" aria-describedby="stub-need">Start triage for 058</button><span id="stub-need" class="hint self-center">Choose sex and age band first</span><button class="btn btn-outline btn-lg">Cancel</button></div>
    <p class="hint mt-4">If the desk later shows a different patient on 058, the merge is flagged for review; nothing is overwritten.</p>
  </div></div>`;
}

export function render(ctx) {
  const s = ctx.state;
  let left = retriageList(ctx, { selected: '047' });
  let right;
  ctx.showFired = ['suggested', 'confirm-patient', 'override', 'offline', 'unit-slip'].includes(s);
  if (s === 'default' || s === 'cold-start') right = formPane(ctx, { values: empty, bar: decisionBar('none') });
  else if (s === 'keypad') right = formPane(ctx, { values: { ...empty, airway: 'Patent', stridor: 'No' }, bar: decisionBar('none'), keypadFor: 'rr', overlay: keypad() });
  else if (s === 'suggested') right = formPane(ctx, { values: filled, bar: decisionBar('suggested') });
  else if (s === 'incomplete') right = formPane(ctx, { values: partial, bar: decisionBar('incomplete') });
  else if (s === 'unit-slip') right = formPane(ctx, { values: unitSlip, bar: decisionBar('suggested') });
  else if (s === 'no-pulse') right = formPane(ctx, { values: pulseless, bar: decisionBar('no-pulse'), who: pulselessPatient });
  else if (s === 'override') right = formPane(ctx, { values: filled, bar: overridePanel() });
  else if (s === 'confirm-patient') right = formPane(ctx, { values: filled, bar: decisionBar('suggested'), overlay: confirmPatient() });
  else if (s === 'offline') right = formPane(ctx, { values: filled, bar: decisionBar('suggested'), top: html`<div class="px-6 pt-3 pb-3 bg-card">${alert('warning', 'Offline: you can keep triaging', 'Triages are saved and signed on this tablet first, then sent in order when the connection returns. Zone suggestions work offline.')}</div>` });
  else if (s === 'saved-offline' || s === 'sync-alarm') {
    left = retriageList(ctx, { unsent: '047', override: { token: '047', zone: 'red', r: { state: 'on-time', min: 15 }, last: '10:42', door: false } });
    const top = s === 'sync-alarm'
      ? html`<div class="p-4">${alert('critical-solid', 'Not sent for 2 min: token 047, Meera K, Red', 'The doctor\'s board doesn\'t have this triage yet. Tell the Red-area doctor in person now. The tablet keeps trying; this alarm stays until it is sent.', html`<button class="btn bg-card text-foreground">Details</button>`)}</div>`
      : html`<div class="p-4">${alert('info', 'Saved on this tablet: token 047, Meera K, Red', 'It will be sent automatically when the connection returns. If it isn\'t sent within 60 seconds, an alarm appears.')}</div>`;
    right = html`<div class="h-full flex flex-col">${top}<div class="flex-1 min-h-0 overflow-auto px-6">${html`<div class="panel p-6 max-w-2xl"><p class="eyebrow">Next</p><p class="text-xl font-semibold mt-1">Token 053 · Vinod K · M 60</p><p class="text-muted-foreground">Waiting for first triage · arrived 10:33</p><button class="btn btn-primary btn-lg mt-4">Start triage</button></div>`}</div></div>`;
    ctx.chip = s === 'sync-alarm' ? statusChip('unsynced') : statusChip('offline', '1 min');
  } else if (s === 'stub') { right = stub(); ctx.chip = statusChip('offline', '6 min'); }
  else if (s === 'loading') { left = listSkeleton(); right = html`<div class="p-6 space-y-6" aria-hidden="true"><div class="skeleton h-12 w-1/2"></div><div class="grid grid-cols-4 gap-3">${Array.from({ length: 8 }, () => html`<div class="skeleton h-20"></div>`)}</div><div class="skeleton h-24"></div></div>${loadingLabel('triage form')}`; }
  else if (s === 'empty') right = html`<div class="h-full flex items-center justify-center p-8"><div class="text-center max-w-md"><span class="inline-flex w-14 h-14 rounded-full bg-muted items-center justify-center">${icon('users', 'w-7 h-7')}</span><h2 class="text-xl mt-3">No patient chosen</h2><p class="text-muted-foreground mt-1">Pick a patient on the left or scan the token slip to start a triage.</p><button class="btn btn-primary btn-lg mt-5">${icon('scan')}Scan slip or wristband</button></div></div>`;
  else if (s === 'error') {
    right = errorState({
      title: 'No active rule version on this tablet',
      body: 'The tablet can\'t suggest a zone because it hasn\'t received a rule version it trusts. You can still record the triage and choose the zone; the server checks it with the version in effect.',
      steps: ['Choose the zone yourself and save as usual.', 'Tap Try again when the connection is good.', 'If it persists, tell the system admin: the tablet may need an update.'],
      action: html`<button class="btn btn-primary btn-lg">Record without a suggestion</button><button class="btn btn-outline btn-lg">${icon('refresh')}Try again</button>`,
    });
  }
  return shell(ctx, { title: 'Triage', user: nurse, main: twoPane(left, right), denied: tabletDenied });
}

// Unit slip: show the temperature question in view.
export function mount(ctx) {
  if (ctx.state === 'unit-slip') document.getElementById('temp-field')?.scrollIntoView({ block: 'center' });
}
