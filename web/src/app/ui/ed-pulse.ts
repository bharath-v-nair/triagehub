import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Icon, type IconName } from './icon';

type Group = 'waiting' | 'red' | 'yellow' | 'green';

/**
 * How many open arrivals wait in each place of this ED, counts only: never a name, token or complaint; `longest` is each
 * group's longest wait in minutes among those no doctor has seen yet (null: nobody waiting).
 */
export interface PulseCounts {
  waiting: number;
  red: number;
  yellow: number;
  green: number;
  longest?: Record<Group, number | null>;
}

const GROUPS: Group[] = ['waiting', 'red', 'yellow', 'green'];

/** Each group's longest wait when every one is a whole number ≥ 0 or null; anything else is no waits (never a wrong one). */
function longestOf(body: unknown): Record<Group, number | null> | undefined {
  if (!body || typeof body !== 'object') return undefined;
  const b = body as Record<string, unknown>;
  const ok = GROUPS.every(
    (g) => b[g] === null || (Number.isInteger(b[g]) && (b[g] as number) >= 0),
  );
  return ok
    ? (Object.fromEntries(GROUPS.map((g) => [g, b[g] as number | null])) as Record<
        Group,
        number | null
      >)
    : undefined;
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
        longest: longestOf(b['longest']),
      }
    : null;
}

const ROWS: { key: Group; word: string; meaning: string; icon: IconName | null }[] = [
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
            >{{ r.word }}
            <span class="meaning" [attr.data-testid]="'longest-' + r.key">{{
              counts() ? waitText(r.key) : r.meaning
            }}</span></span
          >
          @if (counts(); as c) {
            <span class="count">{{ c[r.key] }}</span>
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
      grid-template-areas: 'mark word count';
      align-items: center;
      column-gap: 12px;
      padding: 14px 0;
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
    /* Portrait tablet (sign-in band under 900 px): one line, the live dot and total, then shape, word and count per group. */
    @media (max-width: 900px) {
      :host {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 4px 24px;
      }
      .head {
        margin: 0;
      }
      .title,
      .meaning {
        display: none;
      }
      .rows {
        display: flex;
        flex-wrap: wrap;
        gap: 4px 20px;
      }
      .row {
        display: inline-flex;
        gap: 8px;
        padding: 0;
        border: 0;
      }
      .count {
        font-size: 1.25rem;
      }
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

  /**
   * The group's longest wait, in the wall board's words: "not seen 6 min" in a zone (no doctor yet, since arrival), "longest
   * 12 min" in Waiting (for triage); empty when nobody waits or the server sent no waits.
   */
  protected waitText(g: Group): string {
    const m = this.counts()?.longest?.[g];
    if (m === null || m === undefined) return '';
    return g === 'waiting' ? `longest ${m} min` : `not seen ${m} min`;
  }
}
