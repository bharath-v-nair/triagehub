import { NgTemplateOutlet } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { ROUTE_ROLES, hasAnyRole } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import { longDay } from './research-view';
import * as view from './results-view';

/**
 * S21 study results: what the analysis of one data freeze found, for the investigator, the biostatistician and the analyst. The
 * screen computes no statistics; it shows the files that `analysis/` made. Each figure is a table too, with one plain sentence.
 */
@Component({
  selector: 'th-results-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, NgTemplateOutlet, RouterLink],
  templateUrl: './results-screen.html',
  styleUrl: './results-screen.css',
})
export class ResultsScreen {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);

  protected readonly view = view;
  protected readonly report = `${API_BASE}/research/results/report`;
  protected readonly longDay = longDay;
  protected readonly periods = Array.from({ length: 8 }, (_, i) => i + 1);

  protected readonly data = signal<view.StudyResults | null>(null);
  protected readonly problem = signal<string | null>(null);
  protected readonly results = computed(() => this.data()?.results ?? null);
  protected readonly grid = computed(() => view.grid(this.results()!));
  protected readonly checks = computed(() => view.checks(this.results()!));
  protected readonly subgroups = computed(() => view.subgroups(this.results()!));
  /** The trials with a known answer: two sets with the effect, one without. */
  protected readonly trials = computed(() => {
    const { effect, fresh, noEffect } = this.data()!.method;
    return [
      { title: 'With the effect', score: effect },
      { title: 'With the effect, second set', score: fresh },
      { title: 'With no effect', score: noEffect },
    ];
  });
  /** The investigator reads the results but has no freezes screen. */
  protected readonly opensFreezes = computed(() =>
    hasAnyRole(this.#session.session(), ROUTE_ROLES.freezes),
  );

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.problem.set(null);
    try {
      this.data.set(
        await firstValueFrom(this.#http.get<view.StudyResults>(`${API_BASE}/research/results`)),
      );
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }
}
