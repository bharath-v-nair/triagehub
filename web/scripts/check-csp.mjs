// Review N3: the built index.html must carry the CSP and need nothing inline to run. Runs after `ng build`.
import { readFileSync } from 'node:fs';

const html = readFileSync(
  new URL('../dist/triagehub-web/browser/index.html', import.meta.url),
  'utf8',
);
const failures = [];
const csp = html.match(/<meta http-equiv="Content-Security-Policy" content="([^"]+)"/)?.[1];
if (!csp) failures.push('no Content-Security-Policy meta tag');
const directive = (name) =>
  csp
    ?.split(';')
    .map((d) => d.trim())
    .find((d) => d.startsWith(`${name} `)) ?? '';
const scriptSrc = directive('script-src');
if (!scriptSrc) failures.push('no script-src');
for (const word of ["'unsafe-inline'", "'unsafe-eval'", 'data:', 'blob:', '*']) {
  if (scriptSrc.split(/\s+/).includes(word)) failures.push(`script-src allows ${word}`);
}
if (directive('object-src') !== "object-src 'none'") failures.push("object-src is not 'none'");
if (directive('base-uri') !== "base-uri 'self'") failures.push("base-uri is not 'self'");
for (const tag of html.match(/<script\b[^>]*>/g) ?? []) {
  if (!/\bsrc=/.test(tag)) failures.push(`inline script: ${tag}`);
}
if (/<[^>]+\son[a-z]+=/i.test(html)) failures.push('inline event handler attribute');
if (/<[^>]+\sstyle=/i.test(html)) failures.push('inline style attribute');

if (failures.length) {
  console.error(`CSP check failed:\n- ${failures.join('\n- ')}`);
  process.exit(1);
}
console.log('CSP check passed');
