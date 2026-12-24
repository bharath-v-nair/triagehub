import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { dispositionLabel } from '../board/labels';
import { ROUTE_ROLES } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { dayTime } from '../research/research-view';
import {
  by,
  changeText,
  fieldText,
  readings,
  remarks,
  steps,
  title,
  type Timeline,
} from './timeline';

const TIME = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  hour: '2-digit',
  minute: '2-digit',
});

/**
 * S10 patient timeline (ADR 0042): one visit by hospital, day and token, or by a link from the patient page or a safety case.
 * The search stays in the address, so a reload and the back button keep the visit.
 */
@Component({
  selector: 'th-timeline-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RouterLink, ZoneChip],
  templateUrl: './timeline-screen.html',
  styleUrl: './timeline-screen.css',
})
export class TimelineScreen {
  readonly #http = inject(HttpClient);
  readonly #router = inject(Router);
  readonly #route = inject(ActivatedRoute);
  readonly #session = inject(SessionService);

  protected readonly by = by;
  protected readonly changeText = changeText;
  protected readonly dayTime = dayTime;
  protected readonly fieldText = fieldText;
  protected readonly outcome = dispositionLabel;
  protected readonly readings = readings;
  protected readonly remarks = remarks;
  protected readonly title = title;
  protected readonly time = (iso: string) => TIME.format(new Date(iso));

  /** The audit search beside this page is not for doctors (ADR 0046). */
  protected readonly log = computed(() =>
    ROUTE_ROLES.auditLog.some((r) => this.#session.session()?.roles?.includes(r)),
  );
  /** A role of one hospital has no choice of hospital. */
  protected readonly central = computed(() => !!this.#session.session()?.central);
  protected readonly search = signal({ site: '', day: '', token: '' });
  protected readonly timeline = signal<Timeline | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly steps = computed(() => steps(this.timeline()?.events ?? []));
  protected readonly broken = computed(
    () => this.timeline()?.changes.filter((c) => !c.intact).length ?? 0,
  );
  protected readonly today = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kolkata' });

  /** The search asked for last: a slow answer to an earlier one must not replace it. */
  #asked = 0;

  constructor() {
    this.#route.queryParamMap.subscribe((q) => {
      const search = {
        site: q.get('site') ?? '',
        day: q.get('day') ?? '',
        token: q.get('token') ?? '',
      };
      this.search.set(search);
      const arrival = q.get('arrival');
      if (arrival || search.token) void this.#load(arrival, search);
      else {
        // An answer that is still on its way belongs to the address before.
        this.#asked++;
        this.loading.set(false);
        this.problem.set(null);
        this.timeline.set(null);
      }
    });
  }

  protected find(site: string, day: string, token: string): void {
    if (!day || !token.trim() || (this.central() && !site)) {
      this.problem.set(
        this.central()
          ? 'Give the hospital, the day and the token.'
          : 'Give the day and the token.',
      );
      return;
    }
    const queryParams = { ...(site ? { site } : {}), day, token: token.trim() };
    const now = this.search();
    // The same search again: the address does not change, so ask here.
    if (now.site === site && now.day === day && now.token === token.trim())
      void this.#load(null, now);
    else void this.#router.navigate([], { relativeTo: this.#route, queryParams });
  }

  async #load(
    arrival: string | null,
    search: { site: string; day: string; token: string },
  ): Promise<void> {
    const asked = ++this.#asked;
    this.loading.set(true);
    this.problem.set(null);
    this.timeline.set(null);
    try {
      const id =
        arrival ??
        (
          await firstValueFrom(
            this.#http.get<{ arrivalId: string }>(`${API_BASE}/timeline`, {
              params: {
                ...(search.site && { site: search.site }),
                day: search.day,
                token: search.token,
              },
            }),
          )
        ).arrivalId;
      const timeline = await firstValueFrom(
        this.#http.get<Timeline>(`${API_BASE}/timeline/${encodeURIComponent(id)}`),
      );
      if (asked !== this.#asked) return;
      this.timeline.set(timeline);
      const { siteCode, day, token } = timeline.visit;
      this.search.set({ site: siteCode, day, token });
    } catch (e) {
      if (asked === this.#asked) this.problem.set(failureText(e));
    } finally {
      if (asked === this.#asked) this.loading.set(false);
    }
  }
}
