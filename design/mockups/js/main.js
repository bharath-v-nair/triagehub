// Renders one mockup: screen.html?s=<screen>&state=<state>&theme=<light|dark>&device=<device>
import { screens, devices } from './manifest.js';

const p = new URLSearchParams(location.search);
const screen = screens.find((s) => s.id === p.get('s')) ?? screens[0];
const state = screen.states[p.get('state')] ? p.get('state') : 'default';
const theme = screen.themes.includes(p.get('theme')) ? p.get('theme') : screen.themes[0];
const device = devices[p.get('device')] ? p.get('device') : screen.devices[0];

const root = document.documentElement;
root.dataset.theme = theme;
root.classList.toggle('dark', theme === 'dark');
root.dataset.density = devices[device].density;
root.dataset.device = device;
document.title = `${screen.title} · ${screen.states[state]} · TriageHub mockup`;

const ctx = { screen: screen.id, state, theme, device, density: devices[device].density, size: devices[device] };
const mod = await import(`./screens/${screen.id}.js`);
document.getElementById('app').innerHTML = String(mod.render(ctx));
await mod.mount?.(ctx);
await document.fonts.ready;
root.dataset.ready = '';
