import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import {
  type AuditKind,
  type AuditSearch,
  KINDS,
  ROLES,
  daysProblem,
  roleName,
  what,
} from './audit';
import { fieldText } from './timeline';

const AT = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
  second: '2-digit',
});

/**
 * S10 audit search (ADR 0046): who did what, over days. The filters stay in the address, so the way back from a timeline keeps
 * them. A typed name does not: it is asked for once and stays on this page.
 */
@Component({
  selector: 'th-audit-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RouterLink],
  templateUrl: './audit-screen.html',
  styleUrl: './audit-screen.css',
})
export class AuditScreen {
  readonly #http = inject(HttpClient);
  readonly #router = inject(Router);
  readonly #route = inject(ActivatedRoute);
  readonly #session = inject(SessionService);

  protected readonly kinds = Object.entries(KINDS) as [AuditKind, string][];
  protected readonly roles = ROLES;
  protected readonly what = what;
  protected readonly roleName = roleName;
  protected readonly fieldText = fieldText;
  protected readonly at = (iso: string) => AT.format(new Date(iso));

  protected readonly central = computed(() => !!this.#session.session()?.central);
  /** The architect asks what happened, not who did it. */
  protected readonly byPerson = computed(() => !!this.#session.session()?.roles?.includes('Admin'));
  protected readonly today = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kolkata' });
  protected readonly filters = signal({ from: '', to: '', site: '', kind: '', role: '' });
  protected readonly person = signal('');
  protected readonly found = signal<AuditSearch | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly broken = computed(
    () => this.found()?.rows.filter((r) => !r.intact).length ?? 0,
  );
  protected readonly count = computed(() => {
    const f = this.found();
    if (!f) return '';
    if (!f.rows.length) return 'Nothing in the log fits this search.';
    if (f.more)
      return `The newest ${f.rows.length}. Choose fewer days or another filter to see older ones.`;
    return f.rows.length === 1 ? '1 row' : `${f.rows.length} rows, newest first`;
  });

  /** The search asked for last: a slow answer to an earlier one must not replace it. */
  #asked = 0;

  constructor() {
    this.#route.queryParamMap.subscribe((q) => {
      const get = (name: string) => q.get(name) ?? '';
      this.filters.set({
        from: get('from') || this.today,
        to: get('to') || this.today,
        site: get('site'),
        kind: get('kind'),
        role: get('role'),
      });
      if (q.has('from')) void this.#load();
      else {
        this.#asked++;
        this.loading.set(false);
        this.found.set(null);
      }
    });
  }

  protected search(filters: Record<string, string>, person: string): void {
    const wrong = daysProblem(filters['from'], filters['to']);
    this.problem.set(wrong);
    if (wrong) return;
    this.person.set(person.trim());
    const queryParams = Object.fromEntries(
      Object.entries(filters)
        .map(([k, v]) => [k, v.trim()])
        .filter(([, v]) => v),
    );
    const now = this.#route.snapshot.queryParamMap;
    const same =
      now.keys.length === Object.keys(queryParams).length &&
      now.keys.every((k) => now.get(k) === queryParams[k]);
    // The same address: the router does nothing, so ask here.
    if (same) void this.#load();
    else void this.#router.navigate([], { relativeTo: this.#route, queryParams });
  }

  async #load(): Promise<void> {
    const asked = ++this.#asked;
    this.loading.set(true);
    this.problem.set(null);
    this.found.set(null);
    const all = { ...this.filters(), person: this.byPerson() ? this.person() : '' };
    try {
      const found = await firstValueFrom(
        this.#http.get<AuditSearch>(`${API_BASE}/audit/search`, {
          params: Object.fromEntries(Object.entries(all).filter(([, v]) => v)),
        }),
      );
      if (asked === this.#asked) this.found.set(found);
    } catch (e) {
      if (asked === this.#asked) this.problem.set(failureText(e));
    } finally {
      if (asked === this.#asked) this.loading.set(false);
    }
  }
}
