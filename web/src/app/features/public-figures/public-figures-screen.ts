import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import {
  type PublicFigures,
  bars,
  count,
  coverage,
  headline,
  latestWithFigure,
  monday,
  span,
  sundayOf,
  weekName,
} from './public-figures';

/**
 * The public page (ADR 0050): what the study's hospitals do, in totals, for anyone. No sign-in and no staff chrome. One week
 * is picked at a time, in the chart, and every hospital's row shows its count of that week.
 */
@Component({
  selector: 'th-public-figures-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  templateUrl: './public-figures-screen.html',
  styleUrl: './public-figures-screen.css',
})
export class PublicFiguresScreen {
  readonly #http = inject(HttpClient);
  protected readonly data = signal<PublicFigures | null>(null);
  protected readonly state = signal<'loading' | 'ok' | 'error' | 'off'>('loading');
  protected readonly picked = signal(0);
  protected readonly head = computed(() => (this.data() ? headline(this.data()!) : ''));
  protected readonly range = computed(() =>
    this.data() ? span(this.data()!.from, this.data()!.to) : '',
  );
  protected readonly week = computed(() => this.data()?.weeks[this.picked()] ?? null);
  protected readonly columns = computed(() => {
    const weeks = this.data()?.weeks ?? [];
    const heights = bars(
      weeks.map((w) => w.arrivals),
      Math.max(0, ...weeks.map((w) => w.arrivals ?? 0)),
    );
    return weeks.map((w, i) => ({
      ...w,
      sunday: sundayOf(w.startsOn),
      monday: monday(w.startsOn),
      height: heights[i],
    }));
  });
  /** One scale for all hospitals, so their bars can be compared. */
  protected readonly rows = computed(() => {
    const sites = this.data()?.sites ?? [];
    const top = Math.max(0, ...sites.flatMap((s) => s.weeks.map((w) => w ?? 0)));
    return sites.map((s) => ({ ...s, heights: bars(s.weeks, top) }));
  });
  protected readonly coverage = computed(() => (this.data() ? coverage(this.data()!) : null));
  protected readonly count = count;
  protected readonly weekName = weekName;

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.state.set('loading');
    try {
      const figures = await firstValueFrom(
        this.#http.get<PublicFigures>(`${API_BASE}/public/figures`),
      );
      this.data.set(figures);
      this.picked.set(latestWithFigure(figures));
      this.state.set('ok');
    } catch (e) {
      this.state.set(e instanceof HttpErrorResponse && e.status === 404 ? 'off' : 'error');
    }
  }
}
