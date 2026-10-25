// The generated theme files must match tokens.json (run `npm run tokens` after editing tokens).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { generate } from '../scripts/build-tokens.mjs';

test('generated files are up to date with tokens.json', () => {
  for (const [path, content] of Object.entries(generate())) {
    const onDisk = readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
    assert.equal(onDisk, content, `${path} is stale: run npm run tokens`);
  }
});

test('the AG Grid theme reads colours from the shared CSS variables', async () => {
  const { gridParams } = await import('../tokens/generated/ag-grid-theme.js');
  assert.match(gridParams.backgroundColor, /^var\(--/);
  assert.match(gridParams.foregroundColor, /^var\(--/);
});

test('the ECharts themes use the site palette, never zone colours', async () => {
  const tokens = JSON.parse(readFileSync(new URL('../tokens/tokens.json', import.meta.url)));
  const { echartsThemes } = await import('../tokens/generated/echarts-theme.js');
  for (const theme of ['light', 'dark']) {
    assert.deepEqual(echartsThemes[theme].color, tokens.color[theme].site);
    const zoneFills = Object.values(tokens.color[theme].zone).map((z) => z.fill.toLowerCase());
    for (const c of echartsThemes[theme].color) assert.ok(!zoneFills.includes(c.toLowerCase()), c);
  }
});
