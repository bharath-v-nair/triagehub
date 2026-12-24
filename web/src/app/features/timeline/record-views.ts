import { ChangeDetectionStrategy, Component, Injectable, computed, inject } from '@angular/core';
import { type Params, RouterLink, RouterLinkActive } from '@angular/router';
import { ROUTE_ROLES } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';

/**
 * The names typed in the audit search, and the last search, in the memory of the page only (ADR 0046). The address carries a key
 * for a name, never the name. Another person at the same device starts with nothing.
 */
@Injectable({ providedIn: 'root' })
export class AuditMemory {
  readonly #session = inject(SessionService);
  #staff: string | null | undefined;
  #names = new Map<string, string>();
  #last: Params = {};

  keep(name: string): string {
    this.#own();
    for (const [key, known] of this.#names) if (known === name) return key;
    const key = crypto.randomUUID().slice(0, 8);
    this.#names.set(key, name);
    return key;
  }

  name(key: string): string | undefined {
    this.#own();
    return this.#names.get(key);
  }

  get last(): Params {
    this.#own();
    return this.#last;
  }
  set last(search: Params) {
    this.#own();
    this.#last = search;
  }

  #own(): void {
    const staff = this.#session.session()?.staffId;
    if (staff === this.#staff) return;
    this.#staff = staff;
    this.#names = new Map();
    this.#last = {};
  }
}

/** The two views of S10. A doctor has the first one only, so for a doctor there is nothing to choose. */
@Component({
  selector: 'th-record-views',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RouterLinkActive],
  template: `
    @if (log()) {
      <nav aria-label="Timeline and audit log">
        <a
          routerLink="/timeline"
          routerLinkActive
          ariaCurrentWhenActive="page"
          [routerLinkActiveOptions]="path"
          >One visit</a
        >
        <a
          routerLink="/timeline/log"
          [queryParams]="memory.last"
          routerLinkActive
          ariaCurrentWhenActive="page"
          [routerLinkActiveOptions]="path"
          >Audit log</a
        >
      </nav>
    }
  `,
  styles: `
    nav {
      display: flex;
      width: fit-content;
      margin: 12px 16px 0;
      border: 1px solid var(--input);
      border-radius: var(--radius-sm);
      overflow: hidden;
    }
    a {
      display: flex;
      align-items: center;
      min-height: 40px;
      padding: 0 16px;
      background: var(--card);
      color: var(--foreground);
      font-weight: 600;
      text-decoration: none;
    }
    a + a {
      border-left: 1px solid var(--input);
    }
    a[aria-current] {
      background: var(--primary);
      color: var(--primary-foreground);
    }
    a:focus-visible {
      outline: 3px solid var(--ring);
      outline-offset: -3px;
    }
  `,
})
export class RecordViews {
  readonly #session = inject(SessionService);
  protected readonly memory = inject(AuditMemory);
  protected readonly path = {
    paths: 'exact',
    queryParams: 'ignored',
    fragment: 'ignored',
    matrixParams: 'ignored',
  } as const;
  protected readonly log = computed(() =>
    ROUTE_ROLES.auditLog.some((r) => this.#session.session()?.roles?.includes(r)),
  );
}
