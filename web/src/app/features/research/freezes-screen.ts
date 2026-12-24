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
import { API_BASE, type Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import { keepFocus } from './focus';
import { dayTime, fileSize, lastFullDay, longDay } from './research-view';

type Freeze = Schemas['Freeze'];
type Log = Schemas['DownloadLog']['downloads'];

const POLL_MS = 3000;
const POLLS = 60;

const ABOUT: Readonly<Record<string, string>> = {
  'visits.csv': 'One row for each visit',
  'data-queries.csv': 'Questions to the sites and their answers',
  'data-dictionary.csv': 'What each column means',
  'README.txt': 'What is included, and what is not',
  'manifest.json': 'Rows, size and SHA-256 of each file',
};

/**
 * S15 data freezes (ADR 0033): the analyst locks the study data up to a day, the biostatistician downloads the same files months
 * later. The SHA-256 beside each file is how a person proves that a copy is the frozen one.
 */
@Component({
  selector: 'th-freezes-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './freezes-screen.html',
  styleUrl: './freezes-screen.css',
})
export class FreezesScreen {
  readonly #http = inject(HttpClient);
  readonly #focus = keepFocus();
  #gone = false;

  protected readonly about = ABOUT;
  protected readonly dayTime = dayTime;
  protected readonly longDay = longDay;
  protected readonly fileSize = fileSize;
  protected readonly count = (n: number) => n.toLocaleString('en-IN');

  protected readonly freezes = signal<Freeze[] | null>(null);
  protected readonly log = signal<Log>([]);
  protected readonly refreshedAt = signal<string | null>(null);
  protected readonly openQueries = signal(0);

  protected readonly writing = signal(false);
  protected readonly label = signal('');
  protected readonly cutoff = signal('');
  protected readonly replaces = signal('');
  /** What runs now: a new freeze, or the file that is on its way. */
  protected readonly busy = signal<string | null>(null);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');

  /** The last day that was over when the study data was refreshed. */
  protected readonly lastDay = computed(() => lastFullDay(this.refreshedAt()));
  protected readonly replacedBy = computed(
    () => new Map(this.freezes()?.flatMap((f) => (f.replaces ? [[f.replaces, f.number]] : []))),
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.#gone = true));
    void this.#load();
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected async write(): Promise<void> {
    this.label.set('');
    this.cutoff.set(this.lastDay());
    this.replaces.set('');
    this.problem.set(null);
    this.done.set('');
    this.writing.set(true);
    this.#focus.to('#fz-label');
    // The count beside a button that cannot be undone must be today's.
    await this.#countOpen().catch(() => undefined);
  }

  protected cancel(): void {
    if (this.busy() === 'new') return;
    this.writing.set(false);
    this.#focus.to('[data-new]');
  }

  protected async lock(e: Event): Promise<void> {
    e.preventDefault();
    if (this.busy()) return;
    this.busy.set('new');
    this.problem.set(null);
    const before = Math.max(0, ...(this.freezes() ?? []).map((f) => f.number));
    try {
      const reply = await firstValueFrom(
        this.#http.post<{ number: number } | null>(`${API_BASE}/research/freezes`, {
          label: this.label().trim(),
          cutoff: this.cutoff(),
          replaces: this.replaces() || null,
        }),
      );
      const number = reply?.number ?? (await this.#locked(before));
      this.writing.set(false);
      await this.#load();
      if (number) this.done.set(`Freeze ${number} is locked.`);
      else
        this.problem.set('The freeze is not ready yet. Look at the list again in a few minutes.');
    } catch (err) {
      // The answer can be lost while the freeze was made: show what exists before the person tries again.
      await this.#load();
      this.problem.set(failureText(err));
    } finally {
      this.busy.set(null);
      this.#focus.ifLost(this.writing() ? '#fz-label' : '[data-new]');
    }
  }

  /** A long freeze goes on after its request: waits until a new number is in the list. */
  async #locked(before: number): Promise<number | null> {
    for (let i = 0; i < POLLS && !this.#gone; i++) {
      await new Promise((next) => setTimeout(next, POLL_MS));
      const { freezes } = await this.#get<Schemas['FreezeList']>('/research/freezes');
      if (freezes[0]?.number > before) return freezes[0].number;
    }
    return null;
  }

  protected async download(freeze: Freeze, name: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(freeze.id + name);
    this.problem.set(null);
    this.done.set('');
    try {
      const file = await firstValueFrom(
        this.#http.get(`${API_BASE}/research/freezes/${freeze.id}/files/${name}`, {
          responseType: 'blob',
        }),
      );
      const link = document.createElement('a');
      link.href = URL.createObjectURL(file);
      link.download = `triagehub-freeze-${freeze.number}-${name}`;
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
      this.done.set(`${name} of freeze ${freeze.number} downloaded.`);
      // The file is here: a log that does not load must not call the download failed.
      await this.#loadLog().catch(() => undefined);
    } catch (err) {
      this.problem.set(await this.#reason(err));
    } finally {
      this.busy.set(null);
    }
  }

  /** The reason of a refused download arrives as a file too. */
  async #reason(err: unknown): Promise<string> {
    if (err instanceof HttpErrorResponse && err.error instanceof Blob) {
      const body = await err.error
        .text()
        .then(JSON.parse)
        .catch(() => null);
      return failureText(new HttpErrorResponse({ error: body, status: err.status }));
    }
    return failureText(err);
  }

  async #load(): Promise<void> {
    try {
      const [list, copy] = await Promise.all([
        this.#get<Schemas['FreezeList']>('/research/freezes'),
        this.#get<Schemas['ReportingCopy']>('/research/copy'),
      ]);
      this.freezes.set(list.freezes);
      this.refreshedAt.set(copy.refreshedAt ?? null);
      await this.#loadLog();
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }

  async #countOpen(): Promise<void> {
    const { queries } = await this.#get<Schemas['DataQueryList']>('/research/queries');
    this.openQueries.set(queries.filter((q) => q.status !== 'closed').length);
  }

  async #loadLog(): Promise<void> {
    this.log.set((await this.#get<Schemas['DownloadLog']>('/research/downloads')).downloads);
  }

  #get<T>(path: string): Promise<T> {
    return firstValueFrom(this.#http.get<T>(`${API_BASE}${path}`));
  }
}
