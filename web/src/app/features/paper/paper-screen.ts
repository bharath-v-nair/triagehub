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
import { PaperPhoto } from './paper-photo';
import {
  FIELD_LABELS,
  type Draft,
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
  toValues,
  written,
} from './paper-view';
import { type Item, put, take as takeOut, typedOver } from './photo-view';

type FormList = Schemas['PaperFormList'];
type FormRow = FormList['forms'][number];
type FormDetail = Schemas['PaperFormDetail'];
type Entry = FormDetail['entries'][number];
type Work =
  { kind: 'new' } | { kind: 'second'; form: FormRow } | { kind: 'settle'; form: FormDetail };

const EMPTY = toValues(blank());

/**
 * S22 paper forms of the control period (ADR 0045): the pile is keyed in here, another person keys a sample again without
 * seeing the first entry, and a difference is settled from the paper.
 */
@Component({
  selector: 'th-paper-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, PaperForm, PaperPhoto, ZoneChip],
  templateUrl: './paper-screen.html',
  styleUrl: './paper-screen.css',
})
export class PaperScreen {
  readonly #http = inject(HttpClient);
  readonly #focus = keepFocus();
  /** Counts what was opened, so a late answer cannot replace a newer form. */
  #asked = 0;
  protected readonly form = viewChild(PaperForm);
  protected readonly photo = viewChild(PaperPhoto);

  protected readonly dayText = dayText;
  protected readonly dayTime = dayTime;
  protected readonly zoneWord = zoneWord;
  protected readonly reading = reading;
  protected readonly empty = EMPTY;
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
  /** The answers taken with a button, as they were then. Each difference is answered from the paper; none is filled in. */
  readonly #picked = signal<ReadonlyMap<string, string>>(new Map());
  readonly #refused = signal<{
    text: string;
    values: PaperValues;
    draft: Draft;
    no: string;
  } | null>(null);
  /** Only for the form exactly as it was refused: after a change, the form is checked again. */
  protected readonly twin = computed(() => {
    const t = this.#refused();
    return t && t.draft === this.form()?.draft() && t.no === this.formNo() ? t : null;
  });
  protected readonly busy = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');

  protected readonly total = computed(() =>
    Object.values(this.list()?.counts ?? {}).reduce((sum, n) => sum + n, 0),
  );
  /** The server sends the newest forms only; older ones are found by their number. */
  protected readonly none = computed(() => {
    const no = this.search().trim();
    if (no) return `No form with the number ${no}.`;
    const status = this.shown();
    if (status === 'waiting') return 'No form waits for a second entry.';
    if (status === 'differs') return 'No difference to settle.';
    return status ? 'No form in this state.' : 'No form keyed in yet.';
  });
  protected readonly more = computed(() => {
    const [list, status] = [this.list(), this.shown()];
    const all = status ? (list?.counts[status] ?? 0) : this.total();
    return !this.search().trim() && all > (list?.forms.length ?? 0);
  });
  protected readonly readings = computed(() => {
    const work = this.work();
    if (work?.kind !== 'settle') return null;
    const entry = (kind: string) => work.form.entries.find((e) => e.kind === kind)!;
    const [first, second] = [entry('first'), entry('second')];
    // The same words on another date ("10:12, same day") need no question: the time goes with the date that is chosen.
    const asked = second.differs.filter(
      (f) => reading(f, first.values) !== reading(f, second.values),
    );
    return { first, second, open: second.differs, asked };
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
    const asked = ++this.#asked;
    try {
      const form = await firstValueFrom(
        this.#http.get<FormDetail>(`${API_BASE}/paper/forms/${row.id}`),
      );
      // Another form was opened while this one was on its way.
      if (asked !== this.#asked) return;
      if (!form.canSettle) {
        const mine = form.status === 'differs';
        this.problem.set(
          mine
            ? 'You made the first entry. Another person settles this form.'
            : `Form ${row.formNo} is settled already.`,
        );
        if (!mine) void this.#load();
        return;
      }
      this.#open({ kind: 'settle', form }, '');
      const { second, asked: fields } = this.readings()!;
      this.start.set(fields.reduce((d, f) => take(d, f, EMPTY), toDraft(second.values)));
      this.#focus.to('#ps-work');
    } catch (err) {
      if (asked === this.#asked) this.problem.set(failureText(err));
    }
  }

  protected used(field: string, values: PaperValues): boolean {
    const now = this.#now(field);
    return this.#picked().get(field) === now && now === written(toDraft(values), field);
  }

  protected use(field: string, values: PaperValues): void {
    this.problem.set(null);
    this.form()?.draft.update((d) => take(d, field, values));
    this.#picked.update((p) => new Map([...p, [field, this.#now(field)]]));
  }

  protected other(entry: Entry, both: { first: Entry; second: Entry }): Entry {
    return entry === both.first ? both.second : both.first;
  }

  /** A reading of the photo that the person has confirmed (ADR 0051). */
  protected fill(item: Item): void {
    this.form()?.draft.update((d) => put(d, item));
  }

  protected readonly typed = (item: Item): string => {
    const draft = this.form()?.draft();
    return draft ? typedOver(draft, item) : '';
  };

  protected unfill(item: Item): void {
    this.form()?.draft.update((d) => takeOut(d, item));
  }

  protected again(): void {
    this.problem.set(null);
    void this.#load();
  }

  /** A paper that is blank there is an answer too, and it needs its own button when both people read something. */
  protected canBeBlank(field: string, first: PaperValues, second: PaperValues): boolean {
    return field !== 'day' && [first, second].every((v) => written(toDraft(v), field) !== '');
  }

  #now(field: string): string {
    return written(this.form()?.draft() ?? blank(), field);
  }

  protected close(): void {
    this.#asked++;
    this.work.set(null);
    this.#refused.set(null);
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
    const unread = this.photo()?.open() ?? 0;
    if (unread) {
      this.problem.set(
        `${unread} ${unread === 1 ? 'reading' : 'readings'} of the photo still ${unread === 1 ? 'needs' : 'need'} your answer: right or wrong.`,
      );
      this.photo()?.remind();
      return;
    }
    const open = (this.readings()?.asked ?? []).filter((f) => {
      const now = this.#now(f);
      return !now && this.#picked().get(f) !== now;
    });
    if (open.length) {
      this.problem.set(
        `Say what the paper says for: ${open.map((f) => this.fieldLabel(f)).join(', ')}.`,
      );
      this.#focus.to('#ps-problem');
      return;
    }
    if (work.kind === 'settle' && !this.reason()) {
      this.problem.set('Choose why the entries differ.');
      this.#focus.to('#pf-reason');
      return;
    }
    const refused = { values, draft: this.form()!.draft(), no: this.formNo() };
    this.busy.set(true);
    this.problem.set(null);
    this.#refused.set(null);
    this.done.set('');
    try {
      await this.#send(work, values, otherPatient);
      await this.#load();
    } catch (err) {
      const code = err instanceof HttpErrorResponse ? err.error?.code : null;
      if (code === 'same_content') this.#refused.set({ ...refused, text: failureText(err) });
      else this.problem.set(failureText(err));
      // Someone else was first: the list behind the form is old.
      if (code === 'not_waiting' || code === 'not_differing') void this.#load();
      this.#focus.to('#ps-problem');
    } finally {
      this.busy.set(false);
    }
  }

  async #send(work: Work, values: PaperValues, otherPatient: boolean): Promise<void> {
    const url = `${API_BASE}/paper/forms`;
    if (work.kind === 'new') {
      const formNo = this.formNo().trim().toUpperCase();
      const photoCallId = this.photo()?.callId();
      const saved = await firstValueFrom(
        this.#http.post<{ status: PaperStatus }>(url, {
          formNo,
          values,
          otherPatient,
          ...(photoCallId ? { photoCallId } : {}),
        }),
      );
      this.done.set(
        `Form ${formNo} saved.${saved.status === 'waiting' ? ' Another person keys it again.' : ''}`,
      );
      // The next form of the pile: same day, empty, and the hand is on the number.
      this.formNo.set('');
      this.photo()?.record(this.form()!.draft());
      this.photo()?.reset();
      this.start.set(blank(values.day));
      // A busy form takes no focus.
      this.busy.set(false);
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
    this.#asked++;
    this.problem.set(null);
    this.#refused.set(null);
    this.done.set('');
    this.formNo.set('');
    this.reason.set('');
    this.#picked.set(new Map());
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
      // The rows of another question must not stand under this one.
      this.list.set(null);
      this.problem.set(failureText(err));
    }
  }
}
