// Token checks: contrast (WCAG 2.2 AA, N27), colour-blind separation and reserved zone colours (design brief).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import {
  wcagContrast, differenceCiede2000,
  filterDeficiencyProt, filterDeficiencyDeuter, filterDeficiencyTrit,
} from 'culori';

const tokens = JSON.parse(readFileSync(new URL('../tokens/tokens.json', import.meta.url)));
const themes = ['light', 'dark'];
const zones = ['red', 'yellow', 'green', 'black'];
const de = differenceCiede2000();
const vision = {
  normal: (c) => c,
  protanopia: filterDeficiencyProt(1),
  deuteranopia: filterDeficiencyDeuter(1),
  tritanopia: filterDeficiencyTrit(1),
};

const text = (fg, bg, label) =>
  assert.ok(wcagContrast(fg, bg) >= 4.5, `${label}: ${fg} on ${bg} is ${wcagContrast(fg, bg).toFixed(2)}:1, needs 4.5:1`);
const shape = (fg, bg, label) =>
  assert.ok(wcagContrast(fg, bg) >= 3, `${label}: ${fg} against ${bg} is ${wcagContrast(fg, bg).toFixed(2)}:1, needs 3:1`);

for (const theme of themes) {
  const c = tokens.color[theme];
  const surfaces = { background: c.background, card: c.card };

  test(`${theme}: body text and controls meet 4.5:1`, () => {
    for (const [name, bg] of Object.entries({ ...surfaces, muted: c.muted })) {
      text(c.foreground, bg, `foreground on ${name}`);
      text(c['muted-foreground'], bg, `muted-foreground on ${name}`);
    }
    text(c['primary-foreground'], c.primary, 'primary button');
    text(c['secondary-foreground'], c.secondary, 'secondary button');
    text(c.link, c.card, 'link on card');
    text(c.link, c.background, 'link on background');
  });

  test(`${theme}: input borders and focus ring meet 3:1`, () => {
    for (const [name, bg] of Object.entries(surfaces)) {
      shape(c.input, bg, `input border on ${name}`);
      shape(c.ring, bg, `focus ring on ${name}`);
    }
  });

  test(`${theme}: zone badges are legible and their shapes stand out`, () => {
    for (const z of zones) {
      const zc = c.zone[z];
      text(zc.ink, zc.fill, `${z} label on its fill`);
      text(zc.fg, zc.tint, `${z} text on its tint`);
      for (const [name, bg] of Object.entries(surfaces)) {
        shape(zc.edge, bg, `${z} edge on ${name}`);
        text(zc.fg, bg, `${z} text on ${name}`);
      }
    }
  });

  test(`${theme}: timer and alert states are legible`, () => {
    const t = c.timer;
    for (const [name, bg] of Object.entries(surfaces)) {
      text(t.dueSoon.fg, bg, `due-soon text on ${name}`);
      shape(t.dueSoon.edge, bg, `due-soon outline on ${name}`);
      shape(t.overdue.edge, bg, `overdue fill edge on ${name}`);
      shape(t.critical.edge, bg, `critical fill edge on ${name}`);
      text(c.alert.warning.fg, bg, `warning text on ${name}`);
      text(c.alert.critical.fg, bg, `critical text on ${name}`);
      text(c.alert.info.fg, bg, `info text on ${name}`);
    }
    text(t.overdue.ink, t.overdue.fill, 'overdue label on fill');
    text(t.critical.ink, t.critical.fill, 'critical label on fill');
    text(t.dueSoon.fg, t.dueSoon.tint, 'due-soon text on its tint');
    for (const k of ['warning', 'critical', 'info']) {
      text(c.alert[k].fg, c.alert[k].tint, `${k} text on its tint`);
      text(c.alert[k].ink, c.alert[k].fill, `${k} label on its fill`);
    }
  });

  test(`${theme}: zones stay apart under colour-blind simulation (ΔE2000 ≥ 10)`, () => {
    for (const [v, sim] of Object.entries(vision)) {
      for (let i = 0; i < zones.length; i++) {
        for (let j = i + 1; j < zones.length; j++) {
          const d = de(sim(c.zone[zones[i]].fill), sim(c.zone[zones[j]].fill));
          assert.ok(d >= 10, `${v}: ${zones[i]} vs ${zones[j]} ΔE ${d.toFixed(1)}`);
        }
      }
    }
  });

  test(`${theme}: site palette has 7 distinct hues that are not zone colours`, () => {
    const sites = c.site;
    assert.equal(sites.length, 7);
    for (const [v, sim] of Object.entries(vision)) {
      const min = v === 'normal' ? 12 : 6.5;
      for (let i = 0; i < sites.length; i++) {
        shape(sites[i], c.card, `site ${i + 1} on chart surface`);
        for (let j = i + 1; j < sites.length; j++) {
          const d = de(sim(sites[i]), sim(sites[j]));
          assert.ok(d >= min, `${v}: site ${i + 1} vs site ${j + 1} ΔE ${d.toFixed(1)}`);
        }
        for (const z of zones) {
          const d = de(sim(sites[i]), sim(c.zone[z].fill));
          assert.ok(d >= 10, `${v}: site ${i + 1} vs zone ${z} ΔE ${d.toFixed(1)}`);
        }
      }
    }
  });

  test(`${theme}: the action colour is not a zone colour`, () => {
    for (const z of zones) {
      const d = de(c.primary, c.zone[z].fill);
      assert.ok(d >= 15, `primary vs zone ${z} ΔE ${d.toFixed(1)}`);
    }
  });
}

// S6 waiting-room display (ADR 0016): dark only, read at 5-10 m, so text is held to 7:1 (WCAG AAA).
// White token numbers, the zone header words (text) and the faint panel tints are checked together.
test('display: tokens, zone headers and tints are legible on the dark display background', () => {
  const c = tokens.color.dark;
  const aaa = (fg, bg, label) =>
    assert.ok(wcagContrast(fg, bg) >= 7, `${label}: ${fg} on ${bg} is ${wcagContrast(fg, bg).toFixed(2)}:1, needs 7:1`);
  for (const [name, bg] of Object.entries({ background: c.background, card: c.card })) {
    aaa('#FFFFFF', bg, `token number on ${name}`);
    text(c['muted-foreground'], bg, `muted text on ${name}`);
  }
  aaa(c['call-flash-ink'], c['call-flash'], 'call banner text while lit');
  // Offline: the last list is dimmed (still >= 3:1, large text) and must look clearly unlike live white.
  for (const [name, bg] of Object.entries({ background: c.background, card: c.card, yellow: c.zone.yellow.tint, green: c.zone.green.tint })) {
    shape(c['display-stale'], bg, `not-live token on ${name}`);
  }
  assert.ok(wcagContrast('#FFFFFF', c['display-stale']) >= 3, 'not-live tokens too close to live white');
  for (const z of ['yellow', 'green']) {
    const zc = c.zone[z];
    aaa('#FFFFFF', zc.tint, `token number on ${z} panel`);
    aaa(zc.fg, zc.tint, `${z} header on its panel`);
    aaa(zc.fg, c.background, `${z} header on the background`);
    aaa(zc.fg, c.card, `${z} area word on the call banner`);
    text(c['muted-foreground'], zc.tint, `muted text on ${z} panel`);
    shape(zc.edge, c.background, `${z} top edge on the background`);
  }
});

test('display: the Yellow and Green panels stay apart from each other and from the background under colour-blind simulation', () => {
  const c = tokens.color.dark;
  for (const [v, sim] of Object.entries(vision)) {
    for (const z of ['yellow', 'green']) {
      const d = de(sim(c.zone[z].tint), sim(c.background));
      assert.ok(d >= 8, `${v}: ${z} panel tint vs background ΔE ${d.toFixed(1)}`);
    }
    for (const k of ['fg', 'edge', 'tint']) {
      const d = de(sim(c.zone.yellow[k]), sim(c.zone.green[k]));
      assert.ok(d >= 10, `${v}: yellow vs green ${k} ΔE ${d.toFixed(1)}`);
    }
  }
});

test('zone fills are the same in both themes (one Red everywhere)', () => {
  for (const z of ['red', 'yellow', 'green']) {
    assert.equal(tokens.color.light.zone[z].fill, tokens.color.dark.zone[z].fill, z);
  }
});

test('every zone pairs with a label, a Malayalam label and its own icon', () => {
  const icons = new Set();
  for (const z of zones) {
    const meta = tokens.zone[z];
    assert.ok(meta.label && meta.labelMl && meta.icon, z);
    icons.add(meta.icon);
  }
  assert.equal(icons.size, zones.length);
});

test('tablet controls are at least 48 px and body text at least 16 px (N27, brief)', () => {
  assert.ok(tokens.density.comfortable.control >= 48);
  assert.ok(tokens.density.comfortable.body >= 16);
});

test('desk and laptop text never drops under 16 px body / 14 px small, and controls are at least 40 px (DESIGN.md)', () => {
  const floor = (v) => (typeof v === 'number' ? v : Number(/^clamp\((\d+(?:\.\d+)?)px/.exec(v)?.[1]));
  assert.ok(floor(tokens.density.compact.body) >= 16);
  assert.ok(floor(tokens.density.compact.small) >= 14);
  assert.ok(tokens.density.compact.control >= 40);
  assert.ok(tokens.density.comfortable.body >= 18);
});

test('motion is functional only: every duration is 200 ms or less', () => {
  for (const [k, v] of Object.entries(tokens.motion.duration)) assert.ok(v <= 200, k);
});

test('form field errors use the warning family (icon + words), not the timer violet (ADR 0019 §4)', () => {
  const kit = readFileSync(new URL('../src/kit.css', import.meta.url), 'utf8');
  const rule = (sel) => kit.match(new RegExp(`${sel.replace(/[.[\]"=]/g, (m) => `\\${m}`)}\\s*\\{([^}]*)\\}`))?.[1] ?? '';
  for (const sel of ['.input[aria-invalid="true"]', '.field-error', '.vital[data-missing="true"]']) {
    const body = rule(sel);
    assert.match(body, /--alert-warning-/, `${sel} uses the warning tokens`);
    assert.doesNotMatch(body, /--alert-critical-|--timer-/, `${sel} uses no violet token`);
  }
  for (const theme of themes) {
    const c = tokens.color[theme];
    for (const bg of [c.background, c.card]) {
      shape(c.alert.warning.fill, bg, `${theme}: invalid-field border`);
      text(c.alert.warning.fg, bg, `${theme}: field error text`);
    }
  }
});
