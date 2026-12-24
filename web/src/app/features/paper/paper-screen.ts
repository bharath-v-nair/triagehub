import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import { keepFocus } from '../research/focus';
import { dayTime } from '../research/research-view';
import { PaperForm } from './paper-form';
import {
  FIELD_LABELS,
  type Field,
  type PaperStatus,
  type PaperValues,
  REASONS,
  STATUS,
  blank,
  dayText,
  reading,
  take,
  toDraft,
} from './paper-view';

type FormList = Schemas['PaperFormList'];
type FormRow = FormList['forms'][number];
type FormDetail = Schemas['PaperFormDetail'];
type Work =
  { kind: 'new' } | { kind: 'second'; form: FormRow } | { kind: 'settle'; form: FormDetail };

/**
 * S22 paper forms of the control period (ADR 0045): the pile is keyed in here, another person keys a sample again without
 * seeing the first entry, and a difference is settled from the paper.
 */
@Component({
  selector: 'th-paper-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, PaperForm, ZoneChip],
  templateUrl: './paper-screen.html',
  styleUrl: './paper-screen.css',
})
export class PaperScreen {
  readonly #http = inject(HttpClient);
  readonly #focus = keepFocus();
  readonly #form = viewChild(PaperForm);

  protected readonly dayText = dayText;
  protected readonly dayTime = dayTime;
  protected readonly zoneWord = zoneWord;
  protected readonly reading = reading;
  protected readonly status = STATUS;
  protected readonly statuses = Object.keys(STATUS) as PaperStatus[];
  protected readonly reasons = REASONS;

  protected readonly list = signal<FormList | null>(null);
  protected readonly shown = signal<PaperStatus | null>(null);
  protected readonly search = signal('');
  protected readonly work = signal<Work | null>(null);
  protected readonly start = signal(blank());
  protected readonly formNo = signal('');
  protected readonly reason = signal<Schemas['PaperSettleReason'] | ''>('');
  protected readonly twin = signal<{ text: string; values: PaperValues } | null>(null);
  protected readonly busy = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');

  protected readonly total = computed(() =>
    Object.values(this.list()?.counts ?? {}).reduce((sum, n) => sum + n, 0),
  );
  protected readonly readings = computed(() => {
    const work = this.work();
    if (work?.kind !== 'settle') return null;
    const entry = (kind: string) => work.form.entries!.find((e) => e.kind === kind)!;
    const [first, second] = [entry('first'), entry('second')];
    return { first, second, fields: second.differs! };
  });

  constructor() {
    void this.#load();
  }

  protected fieldLabel(field: string): string {
    return FIELD_LABELS[field as Field] ?? field;
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected filter(status: PaperStatus | null): void {
    this.shown.set(status);
    void this.#load();
  }

  protected find(e: Event): void {
    this.search.set(this.value(e));
    void this.#load();
  }

  protected add(): void {
    this.#open({ kind: 'new' }, '');
    this.#focus.to('#pf-no');
  }

  protected second(form: FormRow): void {
    this.#open({ kind: 'second', form }, '');
    this.#focus.to('#pf-day');
  }

  protected async settle(row: FormRow): Promise<void> {
    this.problem.set(null);
    try {
      const form = await firstValueFrom(
        this.#http.get<FormDetail>(`${API_BASE}/paper/forms/${row.id}`),
      );
      if (!form.canSettle) {
        this.problem.set('You made the first entry. Another person settles this form.');
        return;
      }
      this.#open({ kind: 'settle', form }, '');
      this.start.set(toDraft(form.entries!.find((e) => e.kind === 'second')!.values!));
      this.#focus.to('#ps-work');
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }

  protected use(field: string, values: PaperValues): void {
    this.#form()?.draft.update((d) => take(d, field, values));
  }

  protected close(): void {
    this.work.set(null);
    this.twin.set(null);
    this.problem.set(null);
    this.#focus.to('#ps-add');
  }

  protected async save(values: PaperValues, otherPatient = false): Promise<void> {
    const work = this.work();
    if (!work || this.busy()) return;
    if (work.kind === 'new' && !this.formNo().trim()) {
      this.problem.set('Type the number of the form.');
      this.#focus.to('#pf-no');
      return;
    }
    if (work.kind === 'settle' && !this.reason()) {
      this.problem.set('Choose why the entries differ.');
      this.#focus.to('#pf-reason');
      return;
    }
    this.busy.set(true);
    this.problem.set(null);
    this.twin.set(null);
    this.done.set('');
    try {
      await this.#send(work, values, otherPatient);
      await this.#load();
    } catch (err) {
      const code = err instanceof HttpErrorResponse ? err.error?.code : null;
      if (code === 'same_content') this.twin.set({ text: failureText(err), values });
      else this.problem.set(failureText(err));
      this.#focus.to('#ps-problem');
    } finally {
      this.busy.set(false);
    }
  }

  async #send(work: Work, values: PaperValues, otherPatient: boolean): Promise<void> {
    const url = `${API_BASE}/paper/forms`;
    if (work.kind === 'new') {
      const formNo = this.formNo().trim().toUpperCase();
      const saved = await firstValueFrom(
        this.#http.post<{ status: PaperStatus }>(url, { formNo, values, otherPatient }),
      );
      this.done.set(
        `Form ${formNo} saved.${saved.status === 'waiting' ? ' Another person keys it again.' : ''}`,
      );
      // The next form of the pile: same day, empty, and the hand is on the number.
      this.formNo.set('');
      this.start.set(blank(values.day));
      this.#focus.to('#pf-no');
    } else if (work.kind === 'second') {
      const saved = await firstValueFrom(
        this.#http.post<{ status: PaperStatus }>(`${url}/${work.form.id}/second`, { values }),
      );
      this.close();
      this.done.set(
        saved.status === 'matched'
          ? `Form ${work.form.formNo}: both entries are the same.`
          : `Form ${work.form.formNo}: the entries differ. Settle it with the paper in hand.`,
      );
    } else {
      await firstValueFrom(
        this.#http.post(`${url}/${work.form.id}/settle`, { values, reason: this.reason() }),
      );
      this.close();
      this.done.set(`Form ${work.form.formNo} settled.`);
    }
  }

  #open(work: Work, day: string): void {
    this.problem.set(null);
    this.twin.set(null);
    this.done.set('');
    this.formNo.set('');
    this.reason.set('');
    this.start.set(blank(day));
    this.work.set(work);
  }

  async #load(): Promise<void> {
    const params: Record<string, string> = {};
    const [status, formNo] = [this.shown(), this.search().trim()];
    if (status) params['status'] = status;
    if (formNo) params['formNo'] = formNo;
    try {
      const reply = await firstValueFrom(
        this.#http.get<FormList>(`${API_BASE}/paper/forms`, { params }),
      );
      // A slow answer to an older question must not replace the newer list.
      if (status === this.shown() && formNo === this.search().trim()) this.list.set(reply);
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }
}
