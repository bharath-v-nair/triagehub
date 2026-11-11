import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { EdPulse } from '../../ui/ed-pulse';
import { Icon, type IconName } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { Scale } from './scale';
import { Stepper } from './stepper';

const ICONS: IconName[] = [
  'stethoscope',
  'activity',
  'pulse',
  'timer',
  'bed',
  'register',
  'monitor',
  'gauge',
  'chart',
  'users',
  'lock',
  'key',
  'printer',
  'search',
  'alert',
  'info',
  'check',
  'wifiOff',
  'sync',
  'keyboard',
  'minus',
  'plus',
];

/**
 * The live specimen of docs/design/DESIGN.md (`/kit`): type scale, colours, zones, timers, controls, icons and motion,
 * rendered by the real kit so screens and this page cannot drift. No sign-in, no patient data.
 */
@Component({
  selector: 'th-kit-specimen',
  imports: [Icon, ZoneChip, EdPulse, Stepper, Scale],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="sheet">
      <header class="page-head head">
        <h1 class="page-title">TriageHub UI kit</h1>
        <span class="synthetic-tag">Synthetic</span>
        <span class="hint"
          >Specimen of docs/design/DESIGN.md · tokens from design/tokens/tokens.json</span
        >
        <span class="toggles">
          <button type="button" class="btn btn-outline btn-sm" (click)="toggle('dark')">
            {{ dark() ? 'Light theme' : 'Dark theme' }}
          </button>
          <button type="button" class="btn btn-outline btn-sm" (click)="toggle('density')">
            {{ tablet() ? 'Desk density' : 'Tablet density' }}
          </button>
        </span>
      </header>

      <section class="block" aria-labelledby="k-type">
        <h2 id="k-type" class="section-title">Type</h2>
        <div class="type">
          <div class="kpi">47</div>
          <span class="hint">KPI · Plex Mono · clamp(40px, 3.2vw, 56px)</span>
          <div class="page-title">Zone board</div>
          <span class="hint">Page title · 1.375rem / 600</span>
          <div class="section-title">Needs doctor now</div>
          <span class="hint">Section · 1.125rem / 600</span>
          <div>Chest pain since morning, sweating. Body text, 16 px desk, 18 px tablet.</div>
          <span class="hint">Body · --density-body</span>
          <div class="small">Arrived 10:42 · Registration desk</div>
          <span class="hint">Small · --density-small (labels, meta)</span>
        </div>
      </section>

      <section class="block" aria-labelledby="k-colour">
        <h2 id="k-colour" class="section-title">Colour: one accent, zones mean zones</h2>
        <div class="swatches">
          @for (s of swatches; track s.v) {
            <div class="swatch">
              <span class="chip" [style.background]="'var(' + s.v + ')'"></span>
              <span class="small">{{ s.name }}</span>
              <code>{{ s.v }}</code>
            </div>
          }
        </div>
      </section>

      <section class="block" aria-labelledby="k-zone">
        <h2 id="k-zone" class="section-title">Zones: bar + tint + shape + word</h2>
        <div class="row-gap">
          <th-zone-chip zone="red" /><th-zone-chip zone="yellow" /><th-zone-chip zone="green" />
          <th-zone-chip zone="black" /><th-zone-chip [zone]="null" />
          <th-zone-chip zone="red" size="lg" />
        </div>
        <ul class="rows">
          @for (z of ['red', 'yellow', 'green']; track z + replay()) {
            <li
              class="zone-row demo-row"
              [attr.data-zone]="z"
              [class.arrival-new]="replay() > 0 && z === 'red'"
            >
              <span class="tok num">05{{ $index + 2 }}</span>
              <span>Synthetic patient · F 4{{ $index }}</span>
              <th-zone-chip [zone]="z" />
              <span class="num wait">{{ 12 + $index * 9 }} min</span>
            </li>
          }
        </ul>
        <button type="button" class="btn btn-outline btn-sm" (click)="replay.set(replay() + 1)">
          Replay new arrival
        </button>
      </section>

      <section class="block" aria-labelledby="k-timer">
        <h2 id="k-timer" class="section-title">Timers: violet, always with words</h2>
        <div class="row-gap">
          <span class="timer" data-timer="on-time">12 min</span>
          <span class="timer" data-timer="due-soon"
            ><svg thIcon="timer"></svg>re-triage in 3 min</span
          >
          <span class="timer" data-timer="overdue"
            ><svg thIcon="alert"></svg>4 min over target</span
          >
          <span class="timer" data-timer="critical"
            ><svg thIcon="alert"></svg>critical · 40 min over</span
          >
        </div>
      </section>

      <section class="block" aria-labelledby="k-controls">
        <h2 id="k-controls" class="section-title">Controls</h2>
        <div class="row-gap">
          <button type="button" class="btn btn-primary">Confirm <th-zone-chip zone="red" /></button>
          <button type="button" class="btn btn-outline">
            <svg thIcon="printer"></svg>Print slip
          </button>
          <button type="button" class="btn btn-secondary">Secondary</button>
          <button type="button" class="btn btn-ghost">Ghost</button>
          <button type="button" class="btn btn-primary" disabled>Disabled</button>
          <span class="small"
            >Register <kbd class="kbd">Enter</kbd> · Search <kbd class="kbd">/</kbd></span
          >
        </div>
        <div class="fields">
          <div>
            <label class="label" for="k-in">Slip token</label>
            <input class="input" id="k-in" value="058" />
          </div>
          <div>
            <label class="label" for="k-bad">SpO2 (%)</label>
            <input
              class="input"
              id="k-bad"
              aria-invalid="true"
              value="188"
              aria-describedby="k-err"
            />
            <p class="field-error" id="k-err">
              <svg thIcon="alert"></svg>0–100 %. Check the reading.
            </p>
          </div>
        </div>
        <div class="row-gap">
          <span class="status-chip" data-status="live"><span class="dot"></span>Live</span>
          <span class="status-chip" data-status="offline"
            ><span class="dot"></span>Offline · data from 3 min ago</span
          >
          <span class="status-chip" data-status="unsynced"><span class="dot"></span>Not sent</span>
        </div>
      </section>

      <section class="block" aria-labelledby="k-readings">
        <h2 id="k-readings" class="section-title">Readings (gloves: 48 px)</h2>
        <div class="readings">
          <div class="vital">
            <span class="v-label">GCS</span>
            <th-stepper
              label="GCS (3–15)"
              unit="/15"
              [min]="3"
              [max]="15"
              [start]="15"
              [value]="gcs()"
              (valueChange)="gcs.set($event)"
            />
          </div>
          <div class="vital pain">
            <span class="v-label">Pain</span>
            <th-scale label="Pain (0–10)" [value]="pain()" (valueChange)="pain.set($event)" />
          </div>
        </div>
      </section>

      <section class="block" aria-labelledby="k-icons">
        <h2 id="k-icons" class="section-title">Icons: Lucide, 20 px, stroke 1.75</h2>
        <ul class="icons">
          @for (i of icons; track i) {
            <li>
              <svg [thIcon]="i"></svg><code>{{ i }}</code>
            </li>
          }
        </ul>
      </section>

      <section class="block pulse-block" data-theme="dark" aria-labelledby="k-pulse">
        <h2 id="k-pulse" class="section-title">ED pulse (sign-in)</h2>
        <th-ed-pulse [counts]="{ waiting: 4, red: 2, yellow: 6, green: 9 }" />
      </section>
    </div>
  `,
  styles: `
    :host {
      display: block;
      background: var(--background);
      color: var(--foreground);
      min-height: 100dvh;
    }
    .sheet {
      max-width: 1120px;
      margin: 0 auto;
      padding-bottom: 64px;
    }
    .head {
      padding-top: 32px;
    }
    .readings {
      display: flex;
      flex-wrap: wrap;
      gap: 12px;
      align-items: start;
    }
    .readings .vital {
      width: 13rem;
    }
    .readings .pain {
      width: 38rem;
      max-width: 100%;
    }
    .toggles {
      display: inline-flex;
      gap: 8px;
      margin-left: auto;
    }
    .block {
      display: grid;
      gap: 16px;
      margin: 0 24px 16px;
      padding: 24px;
      background: var(--card);
      border: 1px solid var(--border);
      border-radius: var(--radius-lg);
    }
    .type {
      display: grid;
      grid-template-columns: minmax(0, 1fr) auto;
      align-items: baseline;
      gap: 12px 24px;
    }
    .small,
    .hint {
      font-size: var(--density-small);
    }
    .hint {
      color: var(--muted-foreground);
    }
    .swatches {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
      gap: 16px;
    }
    .swatch {
      display: grid;
      gap: 4px;
    }
    .swatch .chip {
      height: 48px;
      border-radius: var(--radius);
      border: 1px solid var(--border);
    }
    code {
      font-family: var(--font-mono);
      font-size: 12px;
      color: var(--muted-foreground);
    }
    .row-gap {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 12px;
    }
    .rows {
      display: grid;
      margin: 0;
      padding: 0;
      list-style: none;
      border: 1px solid var(--border);
      border-radius: var(--radius);
      overflow: hidden;
    }
    .demo-row {
      display: grid;
      grid-template-columns: 64px 1fr auto 80px;
      align-items: center;
      gap: 16px;
      min-height: var(--density-row);
      padding: 0 16px 0 20px;
      border-top: 1px solid var(--border);
    }
    .demo-row:first-child {
      border-top: 0;
    }
    .tok {
      font-family: var(--font-mono);
      font-weight: 700;
      font-size: 1.125rem;
    }
    .wait {
      font-family: var(--font-mono);
      text-align: right;
    }
    .fields {
      display: grid;
      grid-template-columns: repeat(2, minmax(0, 320px));
      gap: 16px;
    }
    .icons {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(120px, 1fr));
      gap: 8px;
      margin: 0;
      padding: 0;
      list-style: none;
    }
    .icons li {
      display: flex;
      align-items: center;
      gap: 8px;
    }
    .pulse-block {
      background: var(--accent);
      max-width: 520px;
    }
  `,
})
export class KitSpecimen {
  protected readonly icons = ICONS;
  protected readonly dark = signal(document.documentElement.classList.contains('dark'));
  protected readonly tablet = signal(document.documentElement.dataset['density'] === 'comfortable');
  protected readonly replay = signal(0);
  protected readonly gcs = signal('');
  protected readonly pain = signal('');
  protected readonly swatches = [
    { name: 'Canvas', v: '--background' },
    { name: 'Surface', v: '--card' },
    { name: 'Text', v: '--foreground' },
    { name: 'Secondary text', v: '--muted-foreground' },
    { name: 'Hairline', v: '--border' },
    { name: 'Accent (petrol)', v: '--primary' },
    { name: 'Red zone', v: '--zone-red-fill' },
    { name: 'Yellow zone', v: '--zone-yellow-fill' },
    { name: 'Green zone', v: '--zone-green-fill' },
    { name: 'Black zone', v: '--zone-black-fill' },
    { name: 'Timer overdue', v: '--timer-overdue-fill' },
    { name: 'Warning', v: '--alert-warning-fill' },
  ];

  protected toggle(what: 'dark' | 'density'): void {
    const root = document.documentElement;
    if (what === 'dark') {
      this.dark.set(!this.dark());
      root.classList.toggle('dark', this.dark());
    } else {
      this.tablet.set(!this.tablet());
      root.dataset['density'] = this.tablet() ? 'comfortable' : 'compact';
    }
  }
}
