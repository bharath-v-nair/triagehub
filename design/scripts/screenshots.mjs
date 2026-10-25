// Screenshots of the mockups at device size.
//   node scripts/screenshots.mjs [--out dir] [--set approval] [filter ...]
// Filters match "<screen>-<state>-<theme>-<device>", e.g. s3-confirm or dark.
// --set approval takes the default state of each screen and theme, plus the lock and confirm-patient states
// and the call states of S5 and S6 (ADR 0016).
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { cases } from '../mockups/js/manifest.js';

const args = process.argv.slice(2);
const opt = (name, fallback) => { const i = args.indexOf(name); return i >= 0 ? args.splice(i, 2)[1] : fallback; };
const out = opt('--out', fileURLToPath(new URL('../shots/', import.meta.url)));
const set = opt('--set', 'all');
const filters = args;

const approval = new Set(['default', 'locked', 'locked-alarm', 'confirm-patient', 'suggested', 'patient', 'death-confirm', 'slip']);
let list = cases().map((c) => ({ ...c, name: `${c.screen}-${c.state}-${c.theme}-${c.device}` }));
// ADR 0016 call states: S5 in light only, S6 (dark only) in full.
const approvalExtra = { s5: ['called', 'call-unanswered'], s6: ['call', 'recall', 'ml-first', 'busy', 'offline', 'empty'] };
if (set === 'approval') {
  list = list.filter((c) => (approval.has(c.state) && (c.theme === 'light' || ['default', 'confirm-patient'].includes(c.state)))
    || (approvalExtra[c.screen]?.includes(c.state) && (c.theme === 'light' || c.screen === 's6')));
}
if (filters.length) list = list.filter((c) => filters.every((f) => c.name.includes(f)));

mkdirSync(out, { recursive: true });
const server = spawn(process.execPath, [fileURLToPath(new URL('serve.mjs', import.meta.url))], { stdio: 'ignore' });
await new Promise((r) => setTimeout(r, 400));
const browser = await chromium.launch();
try {
  for (const c of list) {
    const page = await browser.newPage({ viewport: { width: c.width, height: c.height } });
    await page.goto(`http://127.0.0.1:4321/${c.url}`);
    await page.locator('html[data-ready]').waitFor({ state: 'attached' });
    await page.screenshot({ path: `${out}/${c.name}.png` });
    await page.close();
  }
  console.log(`shots: ${list.length} in ${out}`);
} finally {
  await browser.close();
  server.kill();
}
