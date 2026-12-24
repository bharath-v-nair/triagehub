import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { duration } from '../board/duration';
import { dispositionRows, metShare } from '../hospital/hospital';
import { dayTime } from '../research/research-view';
import {
  KINDS,
  RECIPIENTS,
  STATUS,
  TITLES,
  count,
  date,
  dayBars,
  detailNote,
  periodText,
  recipientsOf,
  share,
  switchText,
  type FunderReport,
  type Kind,
  type Recipient,
  type Report,
  type ReportRow,
  type SiteReport,
} from './reports';

/**
 * S16 reports (ADR 0040): the inbox on the left, the report as a page on the right, ready to print or save as PDF. TriageHub
 * sends nothing; the person who sent it records to whom.
 */
@Component({
  selector: 'th-reports-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip],
  templateUrl: './reports-screen.html',
  styleUrl: './reports-screen.css',
})
export class ReportsScreen {
  readonly #http = inject(HttpClient);

  protected readonly KINDS = KINDS;
  protected readonly RECIPIENTS = RECIPIENTS;
  protected readonly STATUS = STATUS;
  protected readonly TITLES = TITLES;
  protected readonly count = count;
  protected readonly date = date;
  protected readonly dayTime = dayTime;
  protected readonly duration = duration;
  protected readonly periodText = periodText;
  protected readonly recipientsOf = recipientsOf;
  protected readonly share = share;
  protected readonly switchText = switchText;

  protected readonly kind = signal<Kind | ''>('');
  protected readonly list = signal<Schemas['ReportList'] | null>(null);
  protected readonly report = signal<Report | null>(null);
  /** The report asked for last: a slow answer to an earlier click must not replace it. */
  protected readonly wanted = signal<string | null>(null);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');
  protected readonly busy = signal(false);

  protected readonly kinds = Object.keys(KINDS) as Kind[];
  protected readonly site = computed(() =>
    this.report() && this.report()!.kind !== 'funder'
      ? (this.report()!.content as SiteReport)
      : null,
  );
  protected readonly funder = computed(() =>
    this.report()?.kind === 'funder' ? (this.report()!.content as FunderReport) : null,
  );
  protected readonly note = computed(() => (this.site() ? detailNote(this.site()!) : null));
  protected readonly bars = computed(() => dayBars(this.site()?.days ?? []));
  protected readonly outcomes = computed(() =>
    dispositionRows(this.site()?.figures.dispositions ?? {}),
  );
  /** The report on screen is the one asked for last; until then its tools stay away. */
  protected readonly ready = computed(() => this.report()?.id === this.wanted());
  protected readonly newest = computed(() => {
    const r = this.report();
    return !r || r.revisions[0]?.id === r.id ? null : r.revisions[0];
  });
  protected readonly waits = computed(() => {
    const s = this.site();
    if (!s) return [];
    return [
      {
        zone: null as string | null,
        arrivals: s.figures.arrivals,
        target: s.triageTargetMinutes,
        wait: s.figures.triage,
      },
      ...s.figures.zones.map((z) => ({
        zone: z.zone as string | null,
        arrivals: z.arrivals,
        target: z.targetMinutes,
        wait: z.doctor,
      })),
    ].map((w) => ({ ...w, met: metShare(w.wait) }));
  });

  constructor() {
    void this.load();
  }

  protected value(e: Event): string {
    return (e.target as HTMLSelectElement).value;
  }

  protected choose(kind: string): void {
    this.kind.set(kind as Kind | '');
    // The old list is not of this kind.
    this.list.set(null);
    void this.load();
  }

  /** The first reports of the kind, or the ones after those on screen. */
  protected async load(more = false): Promise<void> {
    const kind = this.kind();
    const before = (more && this.list()?.reports) || [];
    try {
      const list = await firstValueFrom(
        this.#http.get<Schemas['ReportList']>(`${API_BASE}/reports`, {
          params: {
            ...(kind ? { kind } : {}),
            ...(before.length ? { skip: before.length } : {}),
          },
        }),
      );
      if (kind !== this.kind()) return;
      const known = new Set(before.map((r) => r.id));
      this.list.set({
        more: list.more,
        reports: [...before, ...list.reports.filter((r) => !known.has(r.id))],
      });
      this.problem.set(null);
    } catch (e) {
      if (kind !== this.kind()) return;
      this.problem.set(failureText(e));
    }
  }

  protected async open(id: string): Promise<void> {
    this.wanted.set(id);
    this.problem.set(null);
    this.done.set('');
    try {
      const report = await firstValueFrom(this.#http.get<Report>(`${API_BASE}/reports/${id}`));
      if (this.wanted() !== id) return;
      this.report.set(report);
      // Marked only now that a person has it on screen. A mark that fails is made at the next opening.
      await firstValueFrom(this.#http.post(`${API_BASE}/reports/${id}/opened`, {})).then(
        () => this.#status(id, 'opened'),
        () => undefined,
      );
    } catch (e) {
      if (this.wanted() !== id) return;
      this.report.set(null);
      this.problem.set(failureText(e));
    }
  }

  protected async forward(recipient: string): Promise<void> {
    const report = this.report();
    if (!report || !this.ready() || !recipient || this.busy()) return;
    this.busy.set(true);
    this.problem.set(null);
    try {
      await firstValueFrom(
        this.#http.post(`${API_BASE}/reports/${report.id}/forwarded`, { recipient }),
      );
      this.#status(report.id, 'forwarded');
      if (this.wanted() !== report.id) return;
      this.done.set(`Recorded: forwarded to the ${RECIPIENTS[recipient as Recipient]}`);
      // The mark is saved. When this read fails, only the list of marks is old.
      const fresh = await firstValueFrom(
        this.#http.get<Report>(`${API_BASE}/reports/${report.id}`),
      ).catch(() => null);
      if (fresh && this.wanted() === report.id) this.report.set(fresh);
    } catch (e) {
      if (this.wanted() === report.id) this.problem.set(failureText(e));
    } finally {
      this.busy.set(false);
    }
  }

  protected print(): void {
    window.print();
  }

  /** A status only moves forward: opening a forwarded report again leaves it forwarded. */
  #status(id: string, status: ReportRow['status']): void {
    this.list.update(
      (l) =>
        l && {
          ...l,
          reports: l.reports.map((r) =>
            r.id === id && r.status !== 'forwarded' ? { ...r, status } : r,
          ),
        },
    );
  }
}
