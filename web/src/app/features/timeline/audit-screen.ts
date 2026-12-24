import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import {
  type AuditKind,
  type AuditRow,
  type AuditSearch,
  type Filters,
  KINDS,
  ROLES,
  asked,
  dayText,
  daysProblem,
  roleName,
  what,
} from './audit';
import { AuditMemory, RecordViews } from './record-views';
import { fieldText } from './timeline';

const AT = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  weekday: 'short',
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
  second: '2-digit',
});

/**
 * S10 audit search (ADR 0046): who did what, over days. The filters stay in the address, so the way back from a timeline keeps
 * them. A typed name does not: the address has a key to it, and the page keeps it in memory.
 */
@Component({
  selector: 'th-audit-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RecordViews, RouterLink],
  templateUrl: './audit-screen.html',
  styleUrl: './audit-screen.css',
})
export class AuditScreen {
  readonly #http = inject(HttpClient);
  readonly #router = inject(Router);
  readonly #route = inject(ActivatedRoute);
  readonly #session = inject(SessionService);
  readonly #memory = inject(AuditMemory);

  protected readonly kinds = Object.entries(KINDS) as [AuditKind, string][];
  protected readonly roles = ROLES;
  protected readonly REFUSED: ReadonlySet<string> = new Set([
    'session.sign_in_failed',
    'session.pin_failed',
  ]);
  protected readonly what = what;
  protected readonly dayText = dayText;
  protected readonly roleName = roleName;
  protected readonly fieldText = fieldText;
  protected readonly at = (iso: string) => AT.format(new Date(iso));

  protected readonly central = computed(() => !!this.#session.session()?.central);
  /** The architect asks what happened, not who did it. */
  protected readonly byPerson = computed(() => !!this.#session.session()?.roles?.includes('Admin'));
  protected readonly today = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kolkata' });
  protected readonly form = viewChild<ElementRef<HTMLFormElement>>('bar');
  protected readonly filters = signal<Filters>({ from: '', to: '', site: '', kind: '', role: '' });
  protected readonly person = signal('');
  protected readonly found = signal<AuditSearch | null>(null);
  protected readonly nobody = signal(false);
  protected readonly loading = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly broken = computed(
    () => this.found()?.rows.filter((r) => !r.intact).length ?? 0,
  );
  protected readonly count = computed(() => {
    const search = asked(this.filters(), this.person());
    if (this.nobody()) return `No member of staff with “${this.person()}” in the name.`;
    const f = this.found();
    if (!f) return '';
    if (!f.rows.length) return `Nothing in the log fits: ${search}.`;
    const rows = f.rows.length === 1 ? '1 row' : `${f.rows.length} rows, newest first`;
    return `${f.more ? 'The newest ' : ''}${rows}: ${search}`;
  });

  /** The search asked for last: a slow answer to an earlier one must not replace it. */
  #asked = 0;

  constructor() {
    this.#route.queryParamMap.subscribe((q) => {
      const get = (name: string) => q.get(name) ?? '';
      this.#clear();
      this.filters.set({
        from: get('from') || this.today,
        to: get('to') || this.today,
        site: get('site'),
        kind: get('kind'),
        role: get('role'),
      });
      const name = q.has('named') ? this.#memory.name(get('named')) : '';
      this.person.set(name ?? '');
      this.#show();
      if (!q.has('from')) return;
      // Without the name the same search would show everyone, and another person's work would read as theirs.
      if (name === undefined) {
        this.problem.set('The name is not kept after a reload. Type it again and search.');
        return;
      }
      this.#memory.last = Object.fromEntries(q.keys.map((k) => [k, get(k)]));
      void this.#load();
    });
  }

  protected search(filters: Filters, person: string): void {
    const name = person.trim();
    const wrong =
      daysProblem(filters.from, filters.to) ??
      (name.length === 1 ? 'Type at least two letters of the name.' : null);
    if (wrong) {
      this.#clear();
      this.problem.set(wrong);
      return;
    }
    const queryParams = Object.fromEntries(
      Object.entries({ ...filters, named: name && this.#memory.keep(name) })
        .map(([k, v]) => [k, v.trim()])
        .filter(([, v]) => v),
    );
    const now = this.#route.snapshot.queryParamMap;
    const same =
      now.keys.length === Object.keys(queryParams).length &&
      now.keys.every((k) => now.get(k) === queryParams[k]);
    // The same address: the router does nothing, so ask here.
    if (same) {
      this.#clear();
      void this.#load();
    } else void this.#router.navigate([], { relativeTo: this.#route, queryParams });
  }

  protected older(): void {
    if (!this.loading()) void this.#load(this.found()?.rows.at(-1));
  }

  /** Text that was typed and not searched has not changed a signal, so the fields are set by hand. */
  #show(): void {
    const fields = this.form()?.nativeElement.elements;
    for (const [field, value] of Object.entries({ ...this.filters(), person: this.person() })) {
      const at = fields?.namedItem(field);
      if (at instanceof HTMLInputElement || at instanceof HTMLSelectElement) at.value = value;
    }
  }

  #clear(): void {
    this.#asked++;
    this.loading.set(false);
    this.problem.set(null);
    this.nobody.set(false);
    this.found.set(null);
  }

  async #load(last?: AuditRow): Promise<void> {
    const asked = ++this.#asked;
    this.loading.set(true);
    this.problem.set(null);
    const all = {
      ...this.filters(),
      person: this.byPerson() ? this.person() : '',
      before: last?.at ?? '',
      beforeId: last?.id ?? '',
    };
    try {
      const next = await firstValueFrom(
        this.#http.get<AuditSearch>(`${API_BASE}/audit/search`, {
          params: Object.fromEntries(Object.entries(all).filter(([, v]) => v)),
        }),
      );
      if (asked !== this.#asked) return;
      this.found.update((f) =>
        last && f ? { more: next.more, rows: [...f.rows, ...next.rows] } : next,
      );
    } catch (e) {
      if (asked !== this.#asked) return;
      if (e instanceof HttpErrorResponse && e.status === 404) this.nobody.set(true);
      else this.problem.set(failureText(e));
    } finally {
      if (asked === this.#asked) this.loading.set(false);
    }
  }
}
