// Draws made-up paper forms as JPEG photos: node tools/paper-forms/draw.mjs <set> <folder>
// The layout follows the G.O. 998/2020 form (docs/sources/go-998-triage-format.md). The name on every form is covered, as the
// screen does it before a photo is sent. Playwright comes from web/node_modules; the handwriting is a font of the Mac.
import { plain } from './plain.mjs';
import { mkdir, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { BANDS } from '../../web/src/app/features/paper/form-items.ts';
import { label } from '../../web/src/app/core/labels.ts';
import * as sets from './forms.mjs';

const { chromium } = createRequire(new URL('../../web/package.json', import.meta.url))('@playwright/test');
const [set, folder] = process.argv.slice(2);
if (!sets[set] || !folder) throw new Error(`usage: draw.mjs <${Object.keys(sets).join('|')}> <folder>`);

const VITALS = [
  ['RR', 'respiratoryRate', '/min'], ['SpO2', 'spo2', '%'], ['PR', 'heartRate', '/min'], ['SBP', 'systolicBp', 'mmHg'], ['DBP', 'diastolicBp', 'mmHg'],
  ['AVPU', 'avpu', ''], ['GCS', 'gcs', ''], ['SBC', 'singleBreathCount', ''], ['Temp', 'temperature', ''], ['GRBS', 'grbsMgDl', 'mg/dL'],
];
const AVPU = { alert: 'A', voice: 'V', pain: 'P', unresponsive: 'U' };
const TINT = { red: '#c62828', yellow: '#b28704', green: '#2e7d32' };
const esc = (s) => String(s).replace(/[&<>]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' })[c]);

function html({ truth: t, unreadable = [], wrong = {}, note, zone, look = {} }) {
  const smudge = '<svg class="smudge" viewBox="0 0 60 24"><path d="M2 14C9 2 12 23 19 9S30 22 35 8 45 23 58 7M3 9C15 20 27 3 41 17S54 6 57 16M6 18 53 5" /></svg>';
  const hand = (field, text) =>
    unreadable.includes(field) ? smudge
      : text === undefined ? ''
        : `<i>${wrong[field] ? `<s>${esc(wrong[field])}</s> ` : ''}${esc(text)}</i>`;
  const [y, m, d] = (t.day ?? '--').split('-');
  const box = (id) => {
    const on = (t.ticked ?? []).includes(id);
    return `<li><b class="box">${on ? '<i class="tick">✓</i>' : (wrong.ticked ?? []).includes(id) ? '<i class="tick">✓</i><svg class="strike" viewBox="0 0 34 22"><path d="M1 13 33 6 3 19 32 12" /></svg>' : ''}</b>${esc(label(id))}</li>`;
  };
  const vital = ([name, field, unit]) => {
    const v = field === 'avpu' ? AVPU[t.avpu] : field === 'temperature' && t.temperature !== undefined ? `${t.temperature} °${t.temperatureUnit ?? ''}` : t[field];
    return `<td>${name}<br />${hand(field, v)}<small>${unit}</small></td>`;
  };
  return `<!doctype html><meta charset="utf-8" /><style>
    body { margin: 0; background: #6b5a48; width: 1240px; height: 1700px; overflow: hidden }
    .photo { filter: brightness(${look.light ?? 1}) blur(${look.blur ?? 0}px) contrast(${look.contrast ?? 1}); width: 1240px; height: 1700px; background: #6b5a48 }
    .paper { position: absolute; inset: 34px; padding: 34px 40px; box-sizing: border-box; background: #fbfaf4; color: #222; font: 17px/1.32 Arial, sans-serif; transform: rotate(${look.tilt ?? 0}deg) }
    h1 { font-size: 23px; text-align: center; margin: 0 0 16px }
    i { font: 27px/1 'Bradley Hand', 'Noteworthy', cursive; color: #1a2f8a } s { text-decoration-thickness: 3px }
    .cover { display: inline-block; background: #000; width: 380px; height: 34px; vertical-align: middle }
    table { border-collapse: collapse; width: 100%; margin: 14px 0 } td { border: 1px solid #555; padding: 5px 7px; vertical-align: top; height: 52px } small { color: #555; margin-left: 4px }
    .band { border: 2px solid; margin-top: 10px; padding: 6px 10px; display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px }
    h2 { font-size: 17px; margin: 0 } h3 { font-size: 15px; margin: 0 0 3px } ul { list-style: none; margin: 0; padding: 0; font-size: 13.5px } li { display: flex; gap: 6px; margin: 1px 0 }
    .box { position: relative; flex: none; width: 13px; height: 13px; border: 1.5px solid #222; margin-top: 2px } .tick { position: absolute; left: 0; top: -13px; font-size: 30px } .strike { position: absolute; left: -10px; top: -10px; width: 34px; height: 22px; fill: none; stroke: #1a2f8a; stroke-width: 2.5 }
    .smudge { width: 74px; height: 30px; vertical-align: middle; fill: none; stroke: #1a2f8a; stroke-width: 3 }
  </style><div class="photo"><div class="paper"><h1>Emergency Department Triage Form For District / General Hospital</h1>
    Name: <span class="cover"></span> &nbsp; Age: ${hand('age', t.age === undefined ? undefined : `${t.age} ${t.ageUnit === 'months' ? 'months' : 'y'}`)}
    &nbsp; Sex: ${t.sex === 'male' ? '<i>✓</i>' : '□'} M ${t.sex === 'female' ? '<i>✓</i>' : '□'} F
    &nbsp; Date &amp; Time of Examination: ${hand('day', t.day && `${d}/${m}/${y}`)} ${hand('examinedAt', t.examinedAt)}
    <table><tr>${VITALS.map(vital).join('')}</tr></table>
    ${BANDS.map((b) => `<h2 style="color:${TINT[b.zone]}">${b.zone.toUpperCase()}</h2><div class="band" style="border-color:${TINT[b.zone]}">
      ${b.groups.map((g) => `<div><h3>${g.title}</h3><ul>${g.items.map(box).join('')}</ul></div>`).join('')}</div>`).join('')}
    <p>Triage category: ${zone ? `<i>${zone}</i>` : '__________'} ${note ? `<br /><i>${esc(note)}</i>` : ''}</p></div></div>`;
}

await mkdir(folder, { recursive: true });
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1240, height: 1700 } });
for (const form of sets[set]) {
  await page.setContent(html(form));
  await writeFile(path.join(folder, `${form.id}.jpg`), plain(await page.screenshot({ type: 'jpeg', quality: 72 })));
}
await writeFile(path.join(folder, 'forms.json'), `${JSON.stringify(sets[set], null, 1)}\n`); // what the evaluation compares with
await browser.close();
