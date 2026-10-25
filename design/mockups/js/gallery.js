// Gallery: every screen and state, with links to view each at its device size.
import { screens, devices, caseUrl } from './manifest.js';
import { html } from './ui.js';

const view = (c) => `frame.html?${caseUrl(c).split('?')[1]}`;
// Follow an explicit data-theme on the page if one is set, else the system setting.
const root = document.documentElement;
const media = matchMedia('(prefers-color-scheme: dark)');
const applyTheme = () => root.classList.toggle('dark', root.dataset.theme ? root.dataset.theme === 'dark' : media.matches);
applyTheme();
media.addEventListener('change', applyTheme);
new MutationObserver(applyTheme).observe(root, { attributes: true, attributeFilter: ['data-theme'] });

function stateRows(s) {
  return Object.entries(s.states).map(([state, label]) => html`<tr class="border-t border-border">
    <th scope="row" class="py-1.5 pr-4 text-left font-medium">${label} <span class="text-muted-foreground font-normal text-sm">${state}</span></th>
    <td class="py-1.5 whitespace-nowrap">${s.themes.map((theme) => html`<a class="underline text-link mr-3" href="${view({ screen: s.id, state, theme, device: s.devices[0] })}">${theme === 'light' ? 'Light' : 'Dark'}</a>`)}
      ${Object.entries(s.alsoOn ?? {}).filter(([, st]) => st.includes(state)).map(([device]) => s.themes.map((theme) => html`<a class="underline text-link mr-3" href="${view({ screen: s.id, state, theme, device })}">${devices[device].label.split(',')[0]} ${theme}</a>`))}</td></tr>`);
}

document.getElementById('app').innerHTML = String(html`<main class="max-w-6xl mx-auto px-4 py-8 space-y-6">
  <header><h1 class="text-3xl">TriageHub Phase 1 mockups</h1>
    <p class="mt-2 max-w-3xl">Static mockups of the eight Phase 1 screens at their device sizes, in light and dark, with every state. Synthetic data only. Each link opens the screen in a frame at its real size; use the toolbar to switch state and theme.</p>
    <p class="mt-2"><a class="underline text-link" href="kit.html">UI kit (tokens and components)</a> · <a class="underline text-link" href="kit.html?theme=dark">UI kit, dark</a></p></header>
  ${screens.map((s) => html`<section class="panel p-5" aria-labelledby="g-${s.id}">
    <div class="flex flex-wrap items-baseline gap-x-4"><h2 id="g-${s.id}" class="text-xl">${s.title}</h2>
      <p class="text-muted-foreground">${s.users} · ${s.devices.map((d) => `${devices[d].label} ${devices[d].width}×${devices[d].height}`).join(' · ')}</p></div>
    <table class="w-full mt-3"><thead class="sr-only"><tr><th>State</th><th>Views</th></tr></thead><tbody>${stateRows(s)}</tbody></table>
  </section>`)}
</main>`);
document.documentElement.dataset.ready = '';
