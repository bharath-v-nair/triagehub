import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Icon, type IconName } from './icon';

/** How many open arrivals wait in each place of this ED, counts only: never a name, token or complaint. */
export interface PulseCounts {
  waiting: number;
  red: number;
  yellow: number;
  green: number;
}

/**
 * The counts only when every one is a whole number ≥ 0; anything else is no counts (the zone key alone), so a broken
 * answer can never show an ED calmer than it is (a blank Red count, "NaN open").
 */
export function pulseCounts(body: unknown): PulseCounts | null {
  if (!body || typeof body !== 'object') return null;
  const b = body as Record<string, unknown>;
  const keys = ['waiting', 'red', 'yellow', 'green'] as const;
  return keys.every((k) => Number.isInteger(b[k]) && (b[k] as number) >= 0)
    ? {
        waiting: b['waiting'] as number,
        red: b['red'] as number,
        yellow: b['yellow'] as number,
        green: b['green'] as number,
      }
    : null;
}

const ROWS: { key: keyof PulseCounts; word: string; meaning: string; icon: IconName | null }[] = [
  { key: 'red', word: 'Red', meaning: 'Immediate', icon: 'triangle' },
  { key: 'yellow', word: 'Yellow', meaning: 'Urgent', icon: 'circle' },
  { key: 'green', word: 'Green', meaning: 'Non-urgent', icon: 'square' },
  { key: 'waiting', word: 'Waiting', meaning: 'For triage', icon: null },
];

/**
 * The "ED pulse" on sign-in (docs/design/DESIGN.md §Sign-in): this ED's open arrivals per zone, shape + word + number,
 * with a slow breathing dot while the numbers are live. Without counts it shows the zone key alone (what each zone
 * means), never made-up numbers.
 */
@Component({
  selector: 'th-ed-pulse',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="head">
      <span class="title">{{ counts() ? 'In the ED now' : 'Zones' }}</span>
      @if (counts()) {
        <span class="live"><span class="beat" aria-hidden="true"></span>{{ total() }} open</span>
      }
    </div>
    <ul class="rows">
      @for (r of rows; track r.key) {
        <li class="row" [attr.data-zone]="r.icon ? r.key : null">
          <span class="mark zone-text" [attr.data-zone]="r.key">
            @if (r.icon) {
              <svg [thIcon]="r.icon"></svg>
            } @else {
              <span class="ring" aria-hidden="true"></span>
            }
          </span>
          <span class="word"
            >{{ r.word }} <span class="meaning">{{ r.meaning }}</span></span
          >
          @if (counts(); as c) {
            <span class="count">{{ c[r.key] }}</span>
            <span class="bar" aria-hidden="true"
              ><span class="fill" [style.transform]="'scaleX(' + share(c[r.key]) + ')'"></span
            ></span>
          }
        </li>
      }
    </ul>
  `,
  styles: `
    :host {
      display: block;
    }
    .head {
      display: flex;
      align-items: baseline;
      justify-content: space-between;
      margin-bottom: 12px;
    }
    .title {
      font-weight: 600;
      color: var(--foreground);
    }
    .live {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      font-size: var(--density-small);
      color: var(--muted-foreground);
      font-variant-numeric: tabular-nums;
    }
    .beat {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: var(--primary);
      animation: beat 2.4s ease-in-out infinite;
    }
    .rows {
      display: grid;
      margin: 0;
      padding: 0;
      list-style: none;
    }
    .row {
      display: grid;
      grid-template-columns: 24px 1fr auto;
      grid-template-areas: 'mark word count' 'bar bar bar';
      align-items: center;
      column-gap: 12px;
      padding: 12px 0 10px;
      border-top: 1px solid var(--border);
    }
    .mark {
      grid-area: mark;
      display: inline-grid;
      place-items: center;
    }
    .mark .th-icon {
      width: 18px;
      height: 18px;
    }
    .ring {
      width: 16px;
      height: 16px;
      border-radius: 50%;
      border: 2px solid var(--muted-foreground);
    }
    .word {
      grid-area: word;
      font-weight: 600;
    }
    .meaning {
      font-weight: 400;
      color: var(--muted-foreground);
      margin-left: 6px;
    }
    .count {
      grid-area: count;
      font-family: var(--font-mono);
      font-size: 1.75rem;
      font-weight: 500;
      line-height: 1;
      font-variant-numeric: tabular-nums;
    }
    .bar {
      grid-area: bar;
      height: 3px;
      margin-top: 10px;
      border-radius: 2px;
      background: var(--border);
      overflow: hidden;
    }
    .fill {
      display: block;
      height: 100%;
      background: var(--muted-foreground);
      transform-origin: left;
      transition: transform var(--duration-base) var(--ease);
    }
    .row[data-zone='red'] .fill {
      background: var(--zone-red-edge);
    }
    .row[data-zone='yellow'] .fill {
      background: var(--zone-yellow-edge);
    }
    .row[data-zone='green'] .fill {
      background: var(--zone-green-edge);
    }
    @keyframes beat {
      0%,
      100% {
        opacity: 1;
      }
      50% {
        opacity: 0.25;
      }
    }
  `,
})
export class EdPulse {
  /** Null: no live counts on this device yet (the zone key alone). */
  readonly counts = input<PulseCounts | null>(null);
  protected readonly rows = ROWS;
  protected readonly total = computed(() => {
    const c = this.counts();
    return c ? c.waiting + c.red + c.yellow + c.green : 0;
  });

  protected share(n: number): number {
    const c = this.counts();
    const max = c ? Math.max(c.waiting, c.red, c.yellow, c.green, 1) : 1;
    return Math.min(1, n / max);
  }
}
