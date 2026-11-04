// Synthetic data for the mockups. Invented names; UHIDs use a SYN- prefix that can't be real;
// no phone numbers (R13). The demo clock is 10:42 IST, 25 Oct 2026.

export const now = '10:42';
export const site = { name: 'GMC Thiruvananthapuram', short: 'TVM', unit: 'Emergency' };
export const ruleVersion = 'v1 provisional · demo only, not clinically approved';

export const staff = {
  nurses: [
    { name: 'Asha R', role: 'Triage nurse', since: '07:58' },
    { name: 'Biju M', role: 'Triage nurse', since: '08:02' },
    { name: 'Deepa K', role: 'Triage nurse', since: '09:30' },
  ],
  doctor: { name: 'Dr Nikhil S', role: 'ED doctor', since: '08:00' },
  deo: { name: 'Shabna T', role: 'DEO', since: '07:55' },
  admin: { name: 'Vivek A', role: 'System admin' },
  coordinator: { name: 'Leena J', role: 'Project coordinator' },
};

// r = re-triage due: state + minutes (until due, or overdue by). waiting = minutes since arrival;
// zoneSince = when a re-triage raised the zone (the wait then counts from there);
// seenAfter = door-to-doctor minutes once a doctor has taken the patient (F21: Red waits stay short).
// Intervals are the v1 provisional ones: Red 15 min, Yellow 15 min, Green 60 min (ADR 0007).
export const arrivals = [
  { token: '031', name: 'Rajan P', age: 67, sex: 'M', zone: 'red', complaint: 'Chest pain', fired: 'Chest Pain (Red · Medical fast track)', arrived: '09:31', waiting: 71, seenAfter: 3, stage: 'With doctor', r: { state: 'on-time', min: 6 }, seenBy: 'Dr Nikhil S', last: '10:33' },
  { token: '058', name: 'Unknown male ~40', age: 40, sex: 'M', zone: 'red', complaint: 'Road traffic injury, unresponsive', fired: 'P/U score on AVPU or GCS <12', arrived: '10:38', waiting: 4, stage: 'Waiting doctor', r: { state: 'on-time', min: 11 }, unknown: true, last: '10:39' },
  { token: '044', name: 'Lakshmi V', age: 58, sex: 'F', zone: 'red', complaint: 'Breathlessness', fired: 'SpO2 <95% (SpO2 89)', arrived: '10:14', zoneSince: '10:29', waiting: 13, stage: 'Waiting doctor', r: { state: 'due-soon', min: 2 }, last: '10:29' },
  { token: '052', name: 'Thomas J', age: 49, sex: 'M', zone: 'yellow', complaint: 'Snake bite, left foot', fired: 'Animal Bite', arrived: '10:29', waiting: 13, stage: 'Waiting doctor', r: { state: 'due-soon', min: 2 }, mismatch: 'red', last: '10:29' },
  { token: '033', name: 'Fathima S', age: 34, sex: 'F', zone: 'yellow', complaint: 'Acute pain abdomen', fired: 'Acute Pain Abdomen/ Gastroenteritis', arrived: '09:40', waiting: 62, seenAfter: 21, stage: 'Awaiting result', r: { state: 'overdue', min: 9 }, seenBy: 'Dr Nikhil S', last: '10:18' },
  { token: '038', name: 'Arun D', age: 23, sex: 'M', zone: 'yellow', complaint: 'Isolated forearm fracture', fired: 'Isolated Long Bone Fracture', arrived: '09:58', waiting: 44, stage: 'Waiting doctor', r: { state: 'due-soon', min: 4 }, last: '10:31' },
  { token: '041', name: 'Bindu R', age: 45, sex: 'F', zone: 'yellow', complaint: 'Headache, vomiting', fired: 'Headache', arrived: '10:06', waiting: 36, stage: 'Waiting doctor', r: { state: 'on-time', min: 9 }, last: '10:36' },
  { token: '046', name: 'Gopal N', age: 71, sex: 'M', zone: 'yellow', complaint: 'Retention of urine', fired: 'Retention of Urine', arrived: '10:17', waiting: 25, stage: 'Waiting doctor', r: { state: 'on-time', min: 12 }, offlineOrigin: true, last: '10:39' },
  { token: '049', name: 'Aadhi K', age: 4, sex: 'M', zone: 'yellow', complaint: 'Fever with headache', fired: 'Fever with Headache/chest-pain/Jaundice', arrived: '10:24', waiting: 18, stage: 'Waiting doctor', r: { state: 'on-time', min: 14 }, child: true, last: '10:41' },
  { token: '057', name: 'Joseph M', age: 62, sex: 'M', zone: 'yellow', complaint: 'Fall, right hip pain', fired: 'Isolated Long Bone Fracture', arrived: '10:37', waiting: 5, seenAfter: 4, stage: 'With doctor', r: { state: 'on-time', min: 8 }, seenBy: 'Dr Priya V', last: '10:36' },
  { token: '039', name: 'Rekha S', age: 50, sex: 'F', zone: 'yellow', complaint: 'High BP, headache', fired: 'Headache', arrived: '10:01', waiting: 41, stage: 'Waiting doctor', r: { state: 'on-time', min: 5 }, last: '10:32' },
  { token: '048', name: 'Abdul R', age: 44, sex: 'M', zone: 'yellow', complaint: 'Burn, left forearm', fired: 'Burns', arrived: '10:25', waiting: 17, stage: 'Waiting doctor', r: { state: 'on-time', min: 11 }, last: '10:28' },
  { token: '056', name: 'Saritha P', age: 36, sex: 'F', zone: 'yellow', complaint: 'Vomiting since morning', fired: 'Acute Pain Abdomen/ Gastroenteritis', arrived: '10:36', waiting: 6, stage: 'Waiting doctor', r: { state: 'on-time', min: 13 }, last: '10:39' },
  { token: '034', name: 'Sneha M', age: 19, sex: 'F', zone: 'green', complaint: 'Cough, cold', fired: 'Minor symptoms & Low risk Conditions', arrived: '09:44', waiting: 58, stage: 'Waiting doctor', r: { state: 'on-time', min: 46 }, last: '09:48' },
  { token: '037', name: 'Hari S', age: 31, sex: 'M', zone: 'green', complaint: 'Laceration, right hand', fired: 'Abrasions & Lacerations', arrived: '09:55', waiting: 47, stage: 'Waiting doctor', r: { state: 'on-time', min: 21 }, last: '10:03' },
  { token: '040', name: 'Jaya L', age: 52, sex: 'F', zone: 'green', complaint: 'Skin rash', fired: 'Urticaria or Skin Rash', arrived: '10:03', waiting: 39, stage: 'Waiting doctor', r: { state: 'on-time', min: 28 }, last: '10:10' },
  { token: '042', name: 'Ramesh C', age: 38, sex: 'M', zone: 'green', complaint: 'Fever', fired: 'Fever', arrived: '10:09', waiting: 33, stage: 'Waiting doctor', r: { state: 'on-time', min: 34 }, last: '10:16' },
  { token: '045', name: 'Divya A', age: 27, sex: 'F', zone: 'green', complaint: 'Medicolegal examination', fired: 'For Medicolegal Examination or Fitness', arrived: '10:15', waiting: 27, stage: 'Waiting doctor', r: { state: 'on-time', min: 40 }, last: '10:22' },
  { token: '051', name: 'Kiran V', age: 26, sex: 'M', zone: 'green', complaint: 'Ankle sprain', fired: 'Minor symptoms & Low risk Conditions', arrived: '10:27', waiting: 15, stage: 'Waiting doctor', r: { state: 'on-time', min: 48 }, last: '10:30' },
  { token: '054', name: 'Lissy J', age: 61, sex: 'F', zone: 'green', complaint: 'Mild fever, body ache', fired: 'Fever', arrived: '10:34', waiting: 8, stage: 'Waiting doctor', r: { state: 'on-time', min: 52 }, last: '10:34' },
  { token: '035', name: 'Manoj T', age: 40, sex: 'M', zone: 'green', complaint: 'Ear pain', fired: 'Minor symptoms & Low risk Conditions', arrived: '09:50', waiting: 52, stage: 'Waiting doctor', r: { state: 'on-time', min: 18 }, last: '09:54' },
  { token: '047', name: 'Meera K', age: 42, sex: 'F', zone: null, complaint: 'Dizziness, fall at home', arrived: '10:24', waiting: 18, stage: 'Waiting triage', r: { state: 'overdue', min: 8 }, door: true },
  { token: '053', name: 'Vinod K', age: 60, sex: 'M', zone: null, complaint: 'Weakness', arrived: '10:33', waiting: 9, stage: 'Waiting triage', r: { state: 'due-soon', min: 1 }, door: true },
  { token: '055', name: 'Ammini T', age: 83, sex: 'F', zone: null, complaint: 'Breathlessness', arrived: '10:38', waiting: 4, stage: 'Waiting triage', r: { state: 'on-time', min: 6 }, door: true },
  { token: '059', name: 'Unknown female ~25', age: 25, sex: 'F', zone: null, complaint: 'Brought in by ambulance, no signs of life', arrived: '10:41', waiting: 1, stage: 'Brought dead · awaiting doctor', broughtDead: true, unknown: true },
];

// Peak hour for the columns view: extra invented arrivals so a column overflows ("+N more").
// Zones follow the G.O. complaint list (e.g. fever with jaundice is Yellow).
const peakNames = [['Anitha G', 'F', 47, 'Knee pain, swelling', 'green'], ['Babu K', 'M', 58, 'Fever with jaundice', 'yellow'], ['Celine M', 'F', 33, 'Pain abdomen, vomiting', 'yellow'],
  ['Dinesh P', 'M', 29, 'Cut on finger', 'green'], ['Elsy T', 'F', 66, 'Giddiness', 'yellow'], ['Faisal A', 'M', 38, 'Back pain after lifting', 'green'], ['Girija N', 'F', 54, 'Swelling of left leg', 'yellow'],
  ['Harish V', 'M', 21, 'Wrist sprain, cricket', 'green'], ['Indu S', 'F', 41, 'Fever, 3 days', 'green'], ['Jacob L', 'M', 70, 'Cough with phlegm', 'green']];
export const peakExtra = peakNames.map(([name, sex, age, complaint, zone], i) => ({
  token: String(60 + i).padStart(3, '0'), name, sex, age, complaint, zone,
  arrived: `10:${String(32 + i).padStart(2, '0')}`, waiting: 10 - i, stage: 'Waiting doctor', r: { state: 'on-time', min: 20 }, last: '10:40',
}));

export const patientNames = [...new Set(arrivals.concat(peakExtra).map((a) => a.name).concat(['Sajan G', 'Neethu P', 'Usha D', 'Meera Krishnan']))];

// Search results at the desk (B9: partial matches only at this site; cross-site only exact, masked).
export const searchResults = [
  { name: 'Meera K', age: 42, sex: 'F', uhid: 'SYN-0417-2291', last: 'Today 10:24 (token 047)', here: true },
  { name: 'Meera Krishnan', age: 29, sex: 'F', uhid: 'SYN-0388-0042', last: '12 Aug 2026', here: true },
];

export const recentRegistrations = arrivals.filter((a) => !a.broughtDead).slice().sort((a, b) => b.arrived.localeCompare(a.arrived)).slice(0, 8);

export const sites = [
  { code: 'TVM', name: 'GMC Thiruvananthapuram (lead site)', mode: 'triagehub', switched: '1 Sep 2026', today: 214, d2t: 6, onTime: 88, complete: 97 },
  { code: 'S2', name: 'Site 2', mode: 'triagehub', switched: '1 Oct 2026', today: 132, d2t: 8, onTime: 81, complete: 95 },
  { code: 'S3', name: 'Site 3', mode: 'control', switched: '1 Nov 2026', today: 118, d2t: null, onTime: null, complete: 76 },
  { code: 'S4', name: 'Site 4', mode: 'control', switched: '1 Dec 2026', today: 97, d2t: null, onTime: null, complete: 82 },
  { code: 'S5', name: 'Site 5', mode: 'control', switched: '1 Jan 2027', today: 143, d2t: null, onTime: null, complete: 71 },
  { code: 'S6', name: 'Site 6', mode: 'control', switched: '1 Feb 2027', today: 88, d2t: null, onTime: null, complete: 79 },
  { code: 'S7', name: 'Site 7', mode: 'control', switched: '1 Mar 2027', today: 105, d2t: null, onTime: null, complete: 74 },
];
export const periods = ['Aug', 'Sep', 'Oct', 'Nov', 'Dec', 'Jan', 'Feb', 'Mar'];
export const currentPeriod = 2;

export const devicesSeen = [
  { device: 'T2 · Triage tablet 2', site: 'TVM', kind: 'Tablet', seen: '14 min ago', backlog: 2, version: '1.0.3', status: 'Backlog, not seen' },
  { device: 'T1 · Triage tablet 1', site: 'TVM', kind: 'Tablet', seen: 'now', backlog: 0, version: '1.0.3', status: 'OK' },
  { device: 'D1 · Registration desk', site: 'TVM', kind: 'Desk PC', seen: 'now', backlog: 0, version: '1.0.3', status: 'OK' },
  { device: 'W1 · Doctor workstation', site: 'TVM', kind: 'Workstation', seen: 'now', backlog: 0, version: '1.0.3', status: 'OK' },
  { device: 'TV1 · Waiting-room display', site: 'TVM', kind: 'Display', seen: '1 min ago', backlog: 0, version: '1.0.3', status: 'OK' },
  { device: 'T1 · Triage tablet 1', site: 'S2', kind: 'Tablet', seen: '3 min ago', backlog: 1, version: '1.0.3', status: 'Sending' },
  { device: 'D1 · Registration desk', site: 'S2', kind: 'Desk PC', seen: 'now', backlog: 0, version: '1.0.2', status: 'Old version' },
];
