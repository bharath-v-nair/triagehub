// The demo start page, the demo PIN and the dev password live on the server, behind the demo switch (Development +
// Dev:Enrolment; DevEndpoints.cs). The built app serves production too, so it must carry none of them: the lock screen
// shows a PIN only when a demo stack's GET /api/v1/dev/info names one. Runs after `ng build`.
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';

const root = new URL('../dist/triagehub-web/browser/', import.meta.url).pathname;
const files = readdirSync(root, { recursive: true }).filter((f) => /\.(js|html|json|webmanifest)$/.test(f));
const banned = [
  // A PIN as code would hold it: a string literal or a "PIN 4821" text. A bare 4821 (a hash, a number) is fine.
  ['the demo PIN', /["'`]4821["'`]|PIN\W{0,3}4821/i],
  ['the dev password', /dev-only-pass/],
  ['the demo start page', /Open a screen|open-ed\.sh|data-screen=/],
];
const failures = [];
for (const file of files) {
  const text = readFileSync(join(root, file), 'utf8');
  for (const [what, pattern] of banned) if (pattern.test(text)) failures.push(`${file} contains ${what}`);
}
// The hosted demo's own image (HOSTED_DEMO=1) must carry the mark that turns its start screen and demo bar on; no other build may.
const marked = files.includes('index.html') && /name="?triagehub-demo/.test(readFileSync(join(root, 'index.html'), 'utf8'));
const hosted = process.env.HOSTED_DEMO === '1';
if (marked && !hosted) failures.push('index.html has the hosted demo mark');
if (!marked && hosted) failures.push('index.html lacks the hosted demo mark');
if (!files.length) failures.push(`no built files under ${root}`);
if (failures.length) {
  console.error(`Demo check failed:\n- ${failures.join('\n- ')}`);
  process.exit(1);
}
console.log(`Demo check passed: ${files.length} built files carry no demo PIN, dev password or start page.`);
