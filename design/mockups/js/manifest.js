// Single list of Phase 1 screens, their device sizes and the states each one designs.
// Used by the gallery, the mockup renderer, the Playwright checks and the screenshot script.
// Pure data: no DOM access, so Node can import it.

export const devices = {
  tablet: { label: 'Nurse tablet, landscape', width: 1280, height: 800, density: 'comfortable', touch: true },
  desk: { label: 'Registration desk PC', width: 1366, height: 768, density: 'compact' },
  workstation: { label: 'Doctor workstation', width: 1920, height: 1080, density: 'compact' },
  display: { label: 'Waiting-room display, 43"', width: 1920, height: 1080, density: 'display' },
  laptop: { label: 'Central laptop', width: 1440, height: 900, density: 'compact' },
  phone: { label: 'Phone (central roles)', width: 390, height: 844, density: 'comfortable', touch: true },
};

// The seven states the design brief asks of every screen.
export const commonStates = {
  loading: 'Loading (skeletons)',
  empty: 'Empty',
  offline: 'Offline, cached data with its age',
  'cold-start': 'Cold start: connecting to live server',
  error: 'Error with a next step',
  locked: 'Locked: patient data hidden',
  denied: 'Permission denied',
};

const common = Object.keys(commonStates);

export const screens = [
  {
    id: 's1', title: 'S1 Sign-in and lock', users: 'All staff', devices: ['tablet', 'desk'],
    themes: ['light', 'dark'],
    states: {
      default: 'Shift sign-in on a registered device',
      'sign-in-error': 'Wrong username or password',
      'set-pin': 'Set a 4-digit PIN for this device',
      locked: 'Lock screen: staff signed in on this device',
      'locked-alarm': 'Lock screen keeps the unsent-triage alarm (H19)',
      pin: 'Resume: name chosen, PIN keypad',
      'pin-wrong': 'Wrong PIN, tries left',
      'pin-blocked': 'PIN blocked after 5 wrong tries',
      loading: commonStates.loading,
      empty: 'Lock screen with nobody signed in this shift',
      offline: 'Offline: resume only, no shift sign-in',
      'cold-start': commonStates['cold-start'],
      error: 'Sign-in service not responding',
      denied: 'Device not registered to a site',
    },
    alsoOn: { desk: ['default', 'locked', 'pin'] },
  },
  {
    id: 's2', title: 'S2 Registration desk', users: 'DEO', devices: ['desk'],
    themes: ['light', 'dark'],
    states: {
      default: 'Ready: search focused, recent arrivals',
      results: 'Partial search: matches at this site only',
      'cross-site': 'Exact UHID found at another site, masked',
      'new-arrival': 'New arrival form filled',
      registered: 'Registered: token and slip preview',
      unknown: 'Unknown patient',
      'brought-dead': 'Flag brought dead, awaiting doctor',
      slip: 'Token slip, 80 mm',
      ...Object.fromEntries(common.map((s) => [s, commonStates[s]])),
      offline: 'Offline: device token, local search only',
      error: 'eHealth lookup timed out, local matches shown',
    },
  },
  {
    id: 's3', title: 'S3 Triage form', users: 'Triage nurse', devices: ['tablet'],
    themes: ['light', 'dark'],
    states: {
      default: 'New triage, nothing entered',
      keypad: 'Entering a vital on the keypad',
      suggested: 'Suggested zone with the rule that fired',
      incomplete: 'Incomplete suggestion: nurse chooses',
      'unit-slip': 'Temperature 37.4 with °F: "Did you mean °C?" (H25)',
      'no-pulse': 'Unresponsive, no pulse: doctor now, never a zone (H24)',
      override: 'Override down with a reason',
      'confirm-patient': 'Confirm patient before save (H8, S23)',
      'saved-offline': 'Saved on the tablet, waiting to send',
      'sync-alarm': 'Not sent for over 60 s: persistent alarm',
      stub: 'Token not on this tablet: token-linked stub',
      ...Object.fromEntries(common.map((s) => [s, commonStates[s]])),
      empty: 'No patient chosen',
    },
  },
  {
    id: 's4', title: 'S4 Re-triage list', users: 'Triage nurse', devices: ['tablet'],
    themes: ['light', 'dark'],
    states: {
      default: 'Waiting patients by zone, due and overdue first',
      'due-only': 'Filtered to due and overdue',
      ...Object.fromEntries(common.map((s) => [s, commonStates[s]])),
      offline: 'Offline: reminders computed on the tablet',
      empty: 'No one waiting',
    },
  },
  {
    id: 's5', title: 'S5 Zone board and patient view', users: 'ED doctor', devices: ['workstation'],
    themes: ['light', 'dark'],
    states: {
      default: 'Needs doctor now, then the table grouped by zone (D)',
      scrolled: 'Scrolled: the zone header stays on top',
      columns: 'This doctor switched to zone columns (E)',
      'columns-peak': 'Columns at peak hour: "+N more" in a full column',
      called: 'Called to the display, re-called, queued (display full)',
      'call-unanswered': 'Two re-calls unanswered: please check with staff',
      patient: 'Patient view in a side sheet',
      disposition: 'Disposition: second click confirms',
      mismatch: 'Rules say more urgent than the confirmed zone',
      conflict: 'Disposition already recorded (409)',
      'death-confirm': 'Brought dead: doctor confirms death (sets Black)',
      ...Object.fromEntries(common.map((s) => [s, commonStates[s]])),
    },
    alsoOn: { desk: ['default', 'called', 'patient'] },
  },
  {
    id: 's6', title: 'S6 Waiting-room display', users: 'Display (no login)', devices: ['display'],
    themes: ['dark'],
    states: {
      default: 'No call on: waiting panels and With doctor',
      call: 'Call active: token and area in the banner',
      recall: 'Re-call: same token, "Calling again"',
      'ml-first': 'Language order set to Malayalam first',
      busy: 'Busy: two calls, panels page (1 / 3 →), offline desk tokens',
      shifted: 'Layout moved (burn-in guard)',
      loading: commonStates.loading,
      empty: 'No one waiting',
      offline: 'Not live: last list kept, calls paused',
      'cold-start': commonStates['cold-start'],
      error: 'Display cannot reach the server',
      denied: 'Not paired: pairing code',
    },
  },
  {
    id: 'wb', title: 'Staff wall board (new, proposal)', users: 'ED staff (paired TV, no login)', devices: ['display'],
    themes: ['dark'],
    states: {
      default: 'Needs doctor now, then tokens by zone with wait and status',
      peak: 'Peak hour: 34 in the department',
      offline: 'Not live: last board kept and marked old',
      denied: 'Not paired: pairing code',
    },
  },
  {
    id: 's7', title: 'S7 Live ops', users: 'System admin', devices: ['laptop'],
    themes: ['light', 'dark'],
    states: {
      default: 'Health, load, sync backlog, devices',
      alert: 'Device backlog alert (N33)',
      tables: 'Charts shown as data tables',
      ...Object.fromEntries(common.map((s) => [s, commonStates[s]])),
      empty: 'No traffic in the last 15 minutes',
    },
  },
  {
    id: 's8', title: 'S8 Seven-site overview', users: 'PI, coordinator', devices: ['laptop', 'phone'],
    themes: ['light', 'dark'],
    states: {
      default: 'Site modes, today, stepped-wedge heatmap',
      tables: 'Charts shown as data tables',
      ...Object.fromEntries(common.map((s) => [s, commonStates[s]])),
      empty: 'Trial not started: no periods yet',
    },
    alsoOn: { phone: ['default', 'locked'] },
  },
];

// The UI kit page is checked like a screen.
export const kit = { id: 'kit', title: 'UI kit', devices: ['laptop', 'tablet'], themes: ['light', 'dark'] };

export function caseUrl({ screen, state, theme, device }) {
  return `screen.html?s=${screen}&state=${state}&theme=${theme}&device=${device}`;
}

// Every screen × state × theme on its main device, plus the extra devices listed in alsoOn.
export function cases() {
  const out = [];
  for (const s of screens) {
    for (const theme of s.themes) {
      for (const state of Object.keys(s.states)) {
        out.push({ screen: s.id, state, theme, device: s.devices[0] });
      }
      for (const [device, states] of Object.entries(s.alsoOn ?? {})) {
        for (const state of states) out.push({ screen: s.id, state, theme, device });
      }
    }
  }
  return out.map((c) => ({ ...c, ...devices[c.device], url: caseUrl(c) }));
}
