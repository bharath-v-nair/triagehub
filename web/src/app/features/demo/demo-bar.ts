import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { DEMO_SCREENS, demoScreenOf } from '../../core/demo/demo-screens';
import { DemoService } from '../../core/demo/demo.service';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';

/** The hosted demo's bar (ADR 0052): back to the start, and every role one tap away. A phone opens them as a list. */
@Component({
  selector: 'th-demo-bar',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="demo-bar" data-theme="dark" aria-label="Demo">
      <button type="button" class="tab start" (click)="demo.go('/start')">
        <svg thIcon="arrowLeft"></svg><span>Demo start</span>
      </button>
      <button
        type="button"
        class="tab pick"
        aria-controls="demo-roles"
        [attr.aria-expanded]="listed()"
        (click)="listed.set(!listed())"
      >
        {{ label() }}<svg thIcon="chevron"></svg>
      </button>
      <div class="roles" id="demo-roles" [class.listed]="listed() && !demo.opening()">
        @for (s of screens; track s.id) {
          <button
            type="button"
            class="tab"
            [attr.aria-current]="s.id === current() ? 'true' : null"
            [attr.aria-disabled]="demo.opening() ? 'true' : null"
            [class.busy]="demo.opening() === s.id"
            (click)="demo.open(s)"
          >
            {{ s.label }}
          </button>
        }
      </div>
      <p class="said" role="status" [class.on]="said()">
        {{ said() }}
      </p>
    </nav>
  `,
  styles: `
    :host {
      position: sticky;
      top: 0;
      z-index: 30;
      display: block;
    }
    .demo-bar {
      position: relative;
      display: flex;
      align-items: center;
      gap: 4px;
      height: 56px;
      padding: 4px 12px;
      background: var(--accent);
      color: var(--foreground);
    }
    .roles {
      display: flex;
      gap: 4px;
      margin-inline: auto;
    }
    .tab {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      min-width: 48px;
      min-height: 48px;
      padding: 0 12px;
      border: 0;
      border-radius: var(--radius);
      background: transparent;
      color: inherit;
      font: inherit;
      font-size: 15px;
      font-weight: 600;
      white-space: nowrap;
      cursor: pointer;
    }
    .tab .th-icon {
      width: 18px;
      height: 18px;
    }
    .tab[aria-current] {
      background: var(--primary);
      color: var(--primary-foreground);
    }
    .tab.busy {
      box-shadow: inset 0 0 0 2px currentColor;
    }
    .tab:focus-visible {
      outline: 3px solid var(--foreground);
      outline-offset: -5px;
    }
    .tab[aria-current]:focus-visible {
      outline-color: var(--primary-foreground);
    }
    @media (hover: hover) {
      .tab:not([aria-current]):hover {
        text-decoration: underline;
        text-underline-offset: 4px;
      }
    }
    .pick {
      display: none;
      margin-left: auto;
      border: 1px solid currentColor;
    }
    .pick .th-icon {
      transform: rotate(90deg);
    }
    .said {
      position: absolute;
      top: 100%;
      left: 0;
      right: 0;
      margin: 0;
      background: var(--accent);
      text-align: center;
      font-weight: 600;
    }
    .said.on {
      padding: 8px 16px;
    }
    @media (max-width: 1000px) {
      .tab {
        padding: 0 9px;
      }
    }
    @media (max-width: 759px) {
      .roles {
        display: none;
      }
      .roles.listed {
        position: absolute;
        top: 100%;
        left: 0;
        right: 0;
        display: grid;
        padding: 4px 12px 12px;
        background: var(--accent);
        border-bottom: 1px solid var(--border);
      }
      .pick {
        display: inline-flex;
      }
    }
    @media print {
      :host {
        display: none;
      }
    }
  `,
})
export class DemoBar {
  protected readonly demo = inject(DemoService);
  readonly #session = inject(SessionService);
  protected readonly screens = DEMO_SCREENS;
  protected readonly current = computed(() => demoScreenOf(this.#session.session())?.id ?? null);

  /** On a phone the roles are a list that opens under the bar. */
  protected readonly listed = signal(false);
  protected readonly label = computed(
    () => this.screens.find((s) => s.id === this.current())?.label ?? 'Role',
  );

  protected said(): string {
    if (this.demo.problem()) return this.demo.problem();
    if (this.demo.waking()) return 'Waking the server, up to a minute…';
    return this.demo.opening() ? 'Opening…' : '';
  }
}
