// S1 Sign-in, set PIN, lock screen and resume (ADR 0009, ADR 0015 B5).
import { html, icon, alert, errorState, loadingLabel, statusChip } from '../ui.js';
import { shell, lockScreen, initials } from '../shell.js';
import { staff, site } from '../data.js';

function deviceInfo(ctx) {
  return ctx.device === 'desk'
    ? { name: 'Registration desk 1', idle: '5 min', people: [staff.deo, { name: 'Ravi P', role: 'DEO', since: '09:10' }] }
    : { name: 'Triage tablet 2', idle: '2 min', people: staff.nurses };
}

function deviceLine(dev) {
  return html`<p class="flex items-center gap-2 text-muted-foreground">${icon('shield', 'w-5 h-5')}
    <span><strong class="text-foreground">${dev.name}</strong> · registered to ${site.name} ${site.unit}</span></p>`;
}

function signInForm(ctx, { error = false, coldStart = false } = {}) {
  const dev = deviceInfo(ctx);
  return html`<div class="h-full overflow-auto"><div class="max-w-5xl mx-auto px-6 py-8 grid grid-cols-[minmax(0,1fr)_20rem] gap-8 items-start">
    <section class="panel p-8" aria-labelledby="signin-title">
      ${deviceLine(dev)}
      <h2 id="signin-title" class="text-2xl mt-5">Shift sign-in</h2>
      <p class="text-muted-foreground mt-1">Once per shift on this device. You'll then set a 4-digit PIN to resume in seconds.</p>
      ${error ? html`<div class="mt-5">${alert('critical', 'Username or password not recognised', 'Check Caps Lock and try again. Forgot your password? The ED in-charge or system admin can reset it.')}</div>` : ''}
      <form class="mt-6 space-y-5" onsubmit="return false">
        <div><label class="label" for="u">Username</label>
          <input class="input" id="u" autocomplete="username" value="${error ? 'asha.r' : ''}"></div>
        <div><label class="label" for="pw">Password</label>
          <div class="flex gap-2"><input class="input" id="pw" type="password" autocomplete="current-password" ${error ? html`aria-invalid="true" aria-describedby="pw-err" value="wrongpass"` : ''}>
          <button type="button" class="btn btn-outline" aria-label="Show password">Show</button></div>
          ${error ? html`<p class="field-error" id="pw-err">${icon('alert')}Password not recognised</p>` : ''}</div>
        <button class="btn btn-primary btn-lg btn-block">${coldStart ? 'Sign in · waits for the server' : 'Sign in'}</button>
      </form>
    </section>
    <aside class="panel p-5" aria-labelledby="resume-title">
      <h2 id="resume-title" class="font-semibold">Already signed in this shift?</h2>
      <p class="text-muted-foreground text-sm mt-1">Resume with your name and PIN.</p>
      <ul class="mt-3 space-y-2">${dev.people.map((p) => html`<li><button class="btn btn-outline btn-block justify-start">${p.name} <span class="font-normal text-muted-foreground">· ${p.role}</span></button></li>`)}</ul>
    </aside>
  </div></div>`;
}

function pinPad(ctx, { who, filled = 0, message = '', title = 'Enter your PIN', blocked = false }) {
  return html`<section class="h-full overflow-auto" aria-labelledby="pin-title"><div class="max-w-4xl mx-auto px-6 py-8 grid grid-cols-2 gap-10 items-center">
    <div>
      <button class="btn btn-ghost -ml-3">${icon('chevron', 'rotate-180')}Back to names</button>
      <div class="flex items-center gap-4 mt-4">
        <span class="inline-flex items-center justify-center w-16 h-16 rounded-full bg-secondary font-semibold text-2xl" aria-hidden="true">${initials(who.name)}</span>
        <div><p class="text-2xl font-semibold">${who.name}</p><p class="text-muted-foreground">${who.role} · signed in since ${who.since}</p></div>
      </div>
      <h2 id="pin-title" class="text-xl mt-8">${title}</h2>
      <div class="pin-dots mt-4 !justify-start" role="img" aria-label="${filled} of 4 digits entered">${[0, 1, 2, 3].map((i) => html`<span class="${i < filled ? 'on' : ''}"></span>`)}</div>
      ${message ? html`<div class="mt-6">${message}</div>` : ''}
    </div>
    <div class="keypad ${blocked ? 'opacity-40' : ''}" role="group" aria-label="PIN keypad">
      ${['1', '2', '3', '4', '5', '6', '7', '8', '9'].map((k) => html`<button class="key" ${blocked ? html`aria-disabled="true"` : ''}>${k}</button>`)}
      <button class="key key-action" ${blocked ? html`aria-disabled="true"` : ''}>Clear</button><button class="key" ${blocked ? html`aria-disabled="true"` : ''}>0</button><button class="key key-action" aria-label="Delete last digit" ${blocked ? html`aria-disabled="true"` : ''}>${icon('backspace', 'w-6 h-6 mx-auto')}</button>
    </div>
  </div></section>`;
}

function setPin(ctx) {
  const who = { ...deviceInfo(ctx).people[0] };
  return pinPad(ctx, {
    who, filled: 2, title: 'Set a 4-digit PIN for this device',
    message: html`<p class="text-muted-foreground">Step 2 of 2. You'll use it to resume after the screen locks. Avoid 1234, 0000 and your birth year. Works only on this device, this shift.</p>`,
  });
}

function skeleton() {
  return html`<div class="max-w-5xl mx-auto px-6 py-8 grid grid-cols-[minmax(0,1fr)_20rem] gap-8" aria-hidden="true">
    <div class="panel p-8 space-y-5"><div class="skeleton h-5 w-2/3"></div><div class="skeleton h-8 w-1/3"></div>
    <div class="skeleton h-12"></div><div class="skeleton h-12"></div><div class="skeleton h-14"></div></div>
    <div class="panel p-5 space-y-3"><div class="skeleton h-5 w-1/2"></div><div class="skeleton h-12"></div><div class="skeleton h-12"></div></div>
  </div>${loadingLabel('sign-in')}`;
}

function enrol() {
  return html`<div class="h-full overflow-auto"><div class="max-w-xl mx-auto px-6 py-10"><section class="panel p-8" aria-labelledby="enrol-title">
    <span class="text-muted-foreground">${icon('shield', 'w-8 h-8')}</span>
    <h2 id="enrol-title" class="text-2xl mt-3">This device isn't registered to a site</h2>
    <p class="mt-2">Clinical screens only open on registered devices. Ask the system admin for a one-time enrolment code and enter it here.</p>
    <div class="mt-6"><label class="label" for="code">Enrolment code</label><input class="input num tracking-widest text-xl" id="code" inputmode="numeric" placeholder="8 digits"></div>
    <button class="btn btn-primary btn-lg btn-block mt-5">Register this device</button>
    <p class="hint mt-4">Device enrolment is recorded in the audit log. A lost or replaced device is revoked by the admin.</p>
  </section></div></div>`;
}

export function render(ctx) {
  const dev = deviceInfo(ctx);
  const s = ctx.state;
  ctx.lockable = false;
  ctx.lockOptions = { people: dev.people, device: dev.name, idle: dev.idle };
  let main;
  if (s === 'default') main = signInForm(ctx);
  else if (s === 'sign-in-error') main = signInForm(ctx, { error: true });
  else if (s === 'cold-start') main = signInForm(ctx, { coldStart: true });
  else if (s === 'set-pin') main = setPin(ctx);
  else if (s === 'pin') main = pinPad(ctx, { who: dev.people[0], filled: 2 });
  else if (s === 'pin-wrong') main = pinPad(ctx, { who: dev.people[0], filled: 0, message: alert('critical', 'Wrong PIN', `Try again. 3 tries left, then ${dev.people[0].name} needs a full shift sign-in.`) });
  else if (s === 'pin-blocked') main = pinPad(ctx, { who: dev.people[0], filled: 0, title: 'PIN blocked', blocked: true, message: html`${alert('critical', 'PIN blocked after 5 wrong tries', 'Sign in with your username and password to set a new PIN. The attempts are recorded.')}<button class="btn btn-primary btn-lg mt-4">Shift sign-in</button>` });
  else if (s === 'locked-alarm') {
    ctx.chip = statusChip('unsynced');
    ctx.lockNotice = html`<div class="mt-6">${alert('critical-solid', '1 Red triage not sent for 2 min', 'Tell the Red-area doctor in person now. Resume to see which patient. The tablet keeps trying and the screen stays on until it is sent.')}</div>`;
    main = lockScreen(ctx, ctx.lockOptions);
  } else if (s === 'loading') main = skeleton();
  else if (s === 'empty') main = lockScreen(ctx, { ...ctx.lockOptions, people: [] });
  else if (s === 'offline') {
    ctx.lockNotice = html`<div class="mt-6">${alert('warning', 'No connection: shift sign-in needs the network', 'Staff already signed in on this device this shift can resume with their PIN. Anything you record is kept on the device and sent when the connection returns.')}</div>`;
    main = lockScreen(ctx, { ...ctx.lockOptions, offline: true });
  } else if (s === 'error') {
    main = errorState({
      title: 'The sign-in service isn\'t responding',
      body: 'Your username and password were not checked, so nothing has changed.',
      steps: ['Try again in a minute.', 'If you signed in earlier this shift, go back and resume with your PIN.', 'If it keeps failing, call the system admin. Quote reference 7F3A-21.'],
      action: html`<button class="btn btn-primary">${icon('refresh')}Try again</button><button class="btn btn-outline">Resume with PIN</button>`,
    });
  } else if (s === 'denied') main = enrol();
  return shell(ctx, { title: s.startsWith('locked') || s.startsWith('pin') || s === 'empty' || s === 'offline' ? 'Locked' : 'Sign in', main });
}
