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
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { duration } from '../board/duration';
import {
  againstTypical,
  dispositionRows,
  headline,
  hourChart,
  metShare,
  zoneName,
  type HospitalToday,
} from './hospital';

const REFRESH_MS = 60_000;
/** Two refreshes missed: a tab that was hidden shows old figures until the next answer. */
const STALE_MS = 2.5 * REFRESH_MS;
const hhmm = (iso: string) =>
  new Date(iso).toLocaleTimeString('en-IN', {
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
    timeZone: 'Asia/Kolkata',
  });

/**
 * S9 hospital dashboard (ADR 0039): "how is my ED right now, and today?" for the hospital manager. The most urgent thing in
 * words, then who is here by zone, then today against the targets, a typical day and the outcomes. Counts only, no patients.
 * An old result stays on screen with its time when a refresh fails.
 */
@Component({
  selector: 'th-hospital-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip],
  // The screen scrolls and holds nothing to click, so the keyboard needs the screen itself.
  host: { tabindex: '0', role: 'region', 'aria-label': 'Hospital today' },
  templateUrl: './hospital-screen.html',
  styleUrl: './hospital-screen.css',
})
export class HospitalScreen {
  readonly #http = inject(HttpClient);
  protected readonly W = 720;
  protected readonly H = 160;
  protected readonly data = signal<HospitalToday | null>(null);
  protected readonly state = signal<'loading' | 'ok' | 'error' | 'forbidden'>('loading');
  readonly #loadedAt = signal(0);
  readonly #clock = signal(Date.now());
  /** By this device's own clock at the time of loading, so a wrong clock cannot make it look fresh. */
  protected readonly stale = computed(
    () => this.state() !== 'ok' || this.#clock() - this.#loadedAt() > STALE_MS,
  );
  protected readonly head = computed(() => (this.data() ? headline(this.data()!.now) : null));
  protected readonly updated = computed(() => (this.data() ? hhmm(this.data()!.asOf) : ''));
  protected readonly usual = computed(() =>
    this.data() ? againstTypical(this.data()!.arrivals) : '',
  );
  protected readonly chart = computed(() =>
    hourChart(this.data()?.arrivals.hours ?? [], this.W, this.H),
  );
  protected readonly outcomes = computed(() =>
    dispositionRows(this.data()?.figures.dispositions ?? {}),
  );
  protected readonly decided = computed(() => this.outcomes().reduce((n, o) => n + o.count, 0));
  /** Triage and each zone's doctor wait, as rows of one table. */
  protected readonly waits = computed(() => {
    const f = this.data()?.figures;
    if (!f) return [];
    return [
      {
        zone: null as string | null,
        target: this.data()!.targets.triageMinutes,
        wait: f.triage,
        met: metShare(f.triage),
      },
      ...f.zones.map((z) => ({
        zone: z.zone as string | null,
        target: z.targetMinutes,
        wait: z.doctor,
        met: metShare(z.doctor),
      })),
    ];
  });
  protected readonly duration = duration;
  protected readonly zoneName = zoneName;

  constructor() {
    void this.refresh();
    const visible = () => {
      this.#clock.set(Date.now());
      if (document.visibilityState === 'visible') void this.refresh();
    };
    const timer = setInterval(visible, REFRESH_MS);
    document.addEventListener('visibilitychange', visible);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      document.removeEventListener('visibilitychange', visible);
    });
  }

  protected async refresh(): Promise<void> {
    try {
      this.data.set(
        await firstValueFrom(this.#http.get<HospitalToday>(`${API_BASE}/hospital/today`)),
      );
      this.#loadedAt.set(Date.now());
      this.#clock.set(Date.now());
      this.state.set('ok');
    } catch (e) {
      const forbidden = e instanceof HttpErrorResponse && e.status === 403;
      if (forbidden) this.data.set(null);
      this.state.set(forbidden ? 'forbidden' : 'error');
    }
  }
}
