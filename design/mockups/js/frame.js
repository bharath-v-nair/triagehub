// Viewer: shows one mockup in an iframe at its exact device size, scaled to fit the window.
import { screens, devices, caseUrl } from './manifest.js';
import { html } from './ui.js';

const p = new URLSearchParams(location.search);
const screen = screens.find((s) => s.id === p.get('s')) ?? screens[0];
const state = screen.states[p.get('state')] ? p.get('state') : 'default';
const theme = screen.themes.includes(p.get('theme')) ? p.get('theme') : screen.themes[0];
const device = devices[p.get('device')] ? p.get('device') : screen.devices[0];
const d = devices[device];
const go = (o) => `frame.html?${caseUrl({ screen: screen.id, state, theme, device, ...o }).split('?')[1]}`;
const keys = Object.keys(screen.states);
const i = keys.indexOf(state);

document.documentElement.classList.add('dark');
document.documentElement.dataset.theme = 'dark';
document.title = `${screen.title} · ${screen.states[state]} · ${theme}`;
document.getElementById('app').innerHTML = String(html`<div class="h-screen flex flex-col">
  <header class="flex flex-wrap items-center gap-3 px-4 py-2 bg-card border-b border-border">
    <a class="btn btn-ghost btn-sm" href="index.html">All screens</a>
    <h1 class="font-semibold">${screen.title}</h1><span class="text-muted-foreground">${screen.states[state]} · ${d.label} ${d.width}×${d.height}</span>
    <nav class="ml-auto flex gap-2" aria-label="Mockup controls">
      ${i > 0 ? html`<a class="btn btn-outline btn-sm" href="${go({ state: keys[i - 1] })}">Previous state</a>` : ''}
      ${i < keys.length - 1 ? html`<a class="btn btn-outline btn-sm" href="${go({ state: keys[i + 1] })}">Next state</a>` : ''}
      ${screen.themes.length > 1 ? html`<a class="btn btn-outline btn-sm" href="${go({ theme: theme === 'dark' ? 'light' : 'dark' })}">${theme === 'dark' ? 'Light' : 'Dark'}</a>` : ''}
      <a class="btn btn-primary btn-sm" href="${caseUrl({ screen: screen.id, state, theme, device })}">Open full size</a></nav>
  </header>
  <div id="stage" class="flex-1 min-h-0 flex items-start justify-center p-4 bg-background"><div id="box" style="width:${d.width}px;height:${d.height}px;transform-origin:top center">
    <iframe title="${screen.title}, ${screen.states[state]}" src="${caseUrl({ screen: screen.id, state, theme, device })}" width="${d.width}" height="${d.height}" class="border border-border rounded bg-white"></iframe></div></div>
</div>`);
const fit = () => {
  const st = document.getElementById('stage');
  const scale = Math.min(1, (st.clientWidth - 32) / d.width, (st.clientHeight - 32) / d.height);
  document.getElementById('box').style.transform = `scale(${scale})`;
};
addEventListener('resize', fit);
fit();
document.documentElement.dataset.ready = '';
