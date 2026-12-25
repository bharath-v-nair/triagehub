import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { DEMO_SCREENS } from '../../core/demo/demo-screens';
import { DemoService, SLOW_MS } from '../../core/demo/demo.service';
import { Icon } from '../../ui/icon';

/** The hosted demo's start screen (ADR 0052): one main action, the seven roles, and one tap opens each. */
@Component({
  selector: 'th-demo-start',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <main class="split" [attr.aria-busy]="demo.opening() ? 'true' : null">
      <section class="side" data-theme="dark">
        <p class="brand">
          <svg class="mark" viewBox="0 0 32 32" aria-hidden="true">
            <rect width="32" height="32" rx="7" fill="currentColor" />
            <path
              d="M6 17h5l2.5-6 4 11 2.5-5H26"
              stroke="var(--accent)"
              stroke-width="2.5"
              stroke-linejoin="round"
              fill="none"
              stroke-linecap="round"
            />
          </svg>
          TriageHub
        </p>
        <h1>Who needs a doctor first?</h1>
        <p class="line">A demo of emergency triage in seven hospitals. All patients are made up.</p>
        <button
          type="button"
          class="btn btn-primary main"
          [attr.aria-disabled]="demo.opening() ? 'true' : null"
          (click)="demo.open(first)"
        >
          {{ demo.opening() === first.id ? 'Opening…' : 'Open the doctor’s board' }}
        </button>
        <p class="said" role="status" [class.on]="said()">{{ said() }}</p>
        <p class="note">Do not type real details.</p>
      </section>
      <section class="roles" aria-labelledby="roles-title">
        <h2 id="roles-title">Or pick a role</h2>
        <ul>
          @for (s of screens; track s.id) {
            <li>
              <button
                type="button"
                class="role"
                [class.busy]="demo.opening() === s.id"
                [attr.aria-disabled]="demo.opening() ? 'true' : null"
                (click)="demo.open(s)"
              >
                <svg [thIcon]="s.icon"></svg>
                <span class="who">{{ s.label }}</span>
                <span class="what">{{ demo.opening() === s.id ? 'Opening…' : s.what }}</span>
                <svg class="go" thIcon="chevron"></svg>
              </button>
            </li>
          }
        </ul>
      </section>
    </main>
  `,
  styles: `
    .split {
      display: grid;
      grid-template-columns: 5fr 6fr;
      min-height: 100dvh;
    }
    .side {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      padding: 40px 48px;
      background: var(--accent);
      color: var(--foreground);
    }
    p,
    h1,
    h2,
    ul {
      margin: 0;
    }
    .brand {
      display: inline-flex;
      align-items: center;
      gap: 12px;
      font-size: 1.25rem;
      font-weight: 600;
    }
    .mark {
      width: 32px;
      height: 32px;
      color: var(--primary);
    }
    h1 {
      margin-top: clamp(32px, 18vh, 160px);
      max-width: 11ch;
      font-size: clamp(2.25rem, 4.6vw, 3.5rem);
      font-weight: 600;
      line-height: 1.08;
      letter-spacing: -0.025em;
    }
    .line {
      margin-top: 16px;
      font-size: 1.125rem;
      color: var(--muted-foreground);
    }
    .main {
      margin-top: 32px;
      min-height: 60px;
      padding: 0 28px;
      font-size: 1.125rem;
    }
    .said {
      min-height: 1.5em;
      margin-top: 16px;
      font-weight: 600;
    }
    .note {
      margin-top: auto;
      padding-top: 24px;
      font-size: 1rem;
      color: var(--muted-foreground);
    }
    .roles {
      display: flex;
      flex-direction: column;
      justify-content: center;
      padding: 32px 40px;
      background: var(--card);
    }
    h2 {
      padding: 0 16px 8px;
      font-size: 1rem;
      font-weight: 600;
      color: var(--muted-foreground);
    }
    ul {
      padding: 0;
      list-style: none;
    }
    li + li {
      border-top: 1px solid var(--border);
    }
    .role {
      display: grid;
      grid-template-columns: 24px 8.5rem 1fr 20px;
      align-items: center;
      gap: 16px;
      width: 100%;
      min-height: 76px;
      padding: 8px 16px;
      border: 0;
      border-radius: var(--radius);
      background: transparent;
      color: var(--foreground);
      font: inherit;
      text-align: left;
      cursor: pointer;
    }
    .role > .th-icon {
      width: 24px;
      height: 24px;
      color: var(--primary);
    }
    .role > .go {
      width: 20px;
      height: 20px;
      color: var(--muted-foreground);
    }
    .who {
      font-size: 1.125rem;
      font-weight: 600;
    }
    .what {
      font-size: 1rem;
      color: var(--muted-foreground);
    }
    .role.busy,
    .role:active {
      background: var(--accent);
    }
    @media (hover: hover) {
      .role:hover {
        background: var(--muted);
      }
    }
    .role:focus-visible {
      outline: 3px solid var(--ring);
      outline-offset: -3px;
    }
    @media (max-width: 900px) {
      .split {
        grid-template-columns: 1fr;
        grid-template-rows: auto 1fr;
      }
      .side {
        padding: 32px 40px;
      }
      h1 {
        margin-top: 56px;
        max-width: none;
      }
      .role {
        min-height: 88px;
      }
      .note {
        padding-top: 20px;
      }
      /* The roles may be scrolled away from the panel, so the message stays at the bottom edge. */
      .said {
        position: fixed;
        inset: auto 0 0;
        z-index: 10;
        min-height: 0;
        margin: 0;
        background: var(--accent);
      }
      .said.on {
        padding: 16px 24px;
      }
      .roles {
        justify-content: flex-start;
        padding: 24px;
      }
    }
    @media (max-width: 480px) {
      .side {
        padding: 24px;
      }
      h1 {
        margin-top: 24px;
      }
      .main {
        margin-top: 20px;
        width: 100%;
      }
      .roles {
        padding: 16px 8px;
      }
      .role {
        grid-template-columns: 24px 1fr 20px;
        gap: 0 16px;
        min-height: 64px;
      }
      .role > .th-icon {
        grid-row: 1 / 3;
      }
      .role > .go {
        grid-area: 1 / 3 / 3;
      }
      .who {
        align-self: end;
      }
      .what {
        grid-area: 2 / 2;
        align-self: start;
      }
    }
  `,
})
export class DemoStart {
  protected readonly demo = inject(DemoService);
  protected readonly screens = DEMO_SCREENS;
  protected readonly first = DEMO_SCREENS.find((s) => s.id === 'doctor')!;
  readonly #asleep = signal(false);

  constructor() {
    const slow = setTimeout(() => this.#asleep.set(true), SLOW_MS);
    const done = () => {
      clearTimeout(slow);
      this.#asleep.set(false);
    };
    void this.demo.awake().then(done, done);
    inject(DestroyRef).onDestroy(() => clearTimeout(slow));
  }

  protected said(): string {
    if (this.demo.problem()) return this.demo.problem();
    if (this.#asleep() || this.demo.waking()) return 'Waking the server, up to a minute…';
    if (this.demo.opening()) return 'Opening…';
    return this.demo.ended() ? 'Your visit timed out. Pick a role.' : '';
  }
}
