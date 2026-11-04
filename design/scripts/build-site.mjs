// Builds dist/: Tailwind CSS from the tokens, mockup pages and scripts, vendor bundles and fonts.
import { cpSync, mkdirSync, rmSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const at = (p) => fileURLToPath(new URL(`../${p}`, import.meta.url));
rmSync(at('dist'), { recursive: true, force: true });
mkdirSync(at('dist/assets/fonts'), { recursive: true });

execFileSync(process.execPath, [at('node_modules/@tailwindcss/cli/dist/index.mjs'),
  '-i', at('src/styles.css'), '-o', at('dist/assets/app.css'), '--minify'], { stdio: 'inherit', cwd: at('.') });

cpSync(at('mockups'), at('dist'), { recursive: true });
cpSync(at('tokens/generated'), at('dist/tokens'), { recursive: true });
cpSync(at('node_modules/ag-grid-community/dist/ag-grid-community.min.js'), at('dist/vendor/ag-grid-community.min.js'));
cpSync(at('node_modules/echarts/dist/echarts.min.js'), at('dist/vendor/echarts.min.js'));
for (const w of [400, 500, 600, 700]) {
  const f = `ibm-plex-sans-latin-${w}-normal.woff2`;
  cpSync(at(`node_modules/@fontsource/ibm-plex-sans/files/${f}`), at(`dist/assets/fonts/${f}`));
}
for (const w of [400, 500, 600]) {
  const f = `ibm-plex-mono-latin-${w}-normal.woff2`;
  cpSync(at(`node_modules/@fontsource/ibm-plex-mono/files/${f}`), at(`dist/assets/fonts/${f}`));
}
for (const w of [400, 600]) {
  const f = `noto-sans-malayalam-malayalam-${w}-normal.woff2`;
  cpSync(at(`node_modules/@fontsource/noto-sans-malayalam/files/${f}`), at(`dist/assets/fonts/${f}`));
}
console.log('site: dist/ ready');
