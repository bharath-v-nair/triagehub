import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import {
  type Overview,
  type SiteOverview,
  cell,
  crudeComparison,
  formatCount,
  formatMinutes,
  formatPercent,
  headline,
  loweringRow,
  modeLabel,
  modeLine,
  shortDate,
  siteSubtitle,
} from './overview';

const REFRESH_MS = 60_000;
type State = 'loading' | 'ok' | 'error' | 'forbidden';

/** The trial runs on IST whatever the viewer's laptop says (the server's "today" is the IST day too). */
const hhmm = (iso: string) =>
  new Date(iso).toLocaleTimeString('en-IN', {
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
    timeZone: 'Asia/Kolkata',
  });

/**
 * S8 seven-site overview (step 1.11): "is the trial on track?" for the PI and the coordinator. A headline (period, sites
 * on TriageHub, next switch), a table of the sites today, and the stepped wedge: sites × periods, control in neutral,
 * TriageHub in the accent, each cell with its median door-to-triage and arrivals. Zone colours are never used here
 * (ADR 0019 §4). Read only, refreshed every minute; an old result stays on screen with its time when a refresh fails.
 */
@Component({
  selector: 'th-overview-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './overview-screen.html',
  styleUrl: './overview-screen.css',
})
export class OverviewScreen {
  readonly #http = inject(HttpClient);
  protected readonly data = signal<Overview | null>(null);
  protected readonly state = signal<State>('loading');
  protected readonly head = computed(() => (this.data() ? headline(this.data()!) : null));
  protected readonly totalToday = computed(() =>
    (this.data()?.sites ?? []).reduce((sum, s) => sum + s.today.arrivals, 0),
  );
  /** Control against TriageHub periods, crude (the wedge card says so). */
  protected readonly crude = computed(() => crudeComparison(this.data()?.sites ?? []));
  protected readonly modes = computed(() => {
    const c = this.crude();
    return [
      { id: 'control', name: 'Control', fig: c.control },
      { id: 'triagehub', name: 'TriageHub', fig: c.triagehub },
    ];
  });
  protected readonly updated = computed(() => (this.data() ? hhmm(this.data()!.asOf) : ''));
  protected readonly rows = computed(() => {
    const o = this.data();
    if (!o) return [];
    return o.sites.map((s) => ({
      ...s,
      modeText: modeLabel(s.mode),
      modeLine: modeLine(s, o.today),
      subtitle: siteSubtitle(s),
      lowering: loweringRow(s, o.currentPeriod),
      // Only a row's first planned cell names its mode; the dashed fill and the legend carry the rest.
      cells: s.periods.map((p, i) => ({
        ...cell(s, p),
        firstPlanned: p.state === 'planned' && s.periods[i - 1]?.state !== 'planned',
      })),
    }));
  });

  protected readonly formatCount = formatCount;
  protected readonly formatMinutes = formatMinutes;
  protected readonly formatPercent = formatPercent;
  protected readonly shortDate = shortDate;

  constructor() {
    void this.refresh();
    const timer = setInterval(() => void this.refresh(), REFRESH_MS);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  protected waiting(s: SiteOverview): number {
    return s.today.arrivals - s.today.triaged;
  }

  protected async refresh(): Promise<void> {
    try {
      this.data.set(await firstValueFrom(this.#http.get<Overview>(`${API_BASE}/overview/sites`)));
      this.state.set('ok');
    } catch (e) {
      this.state.set(e instanceof HttpErrorResponse && e.status === 403 ? 'forbidden' : 'error');
    }
  }
}
