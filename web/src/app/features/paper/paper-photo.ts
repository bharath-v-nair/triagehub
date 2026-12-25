import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { firstValueFrom, timeout } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import { keepFocus } from '../research/focus';
import {
  type Cover,
  type Item,
  type PhotoReply,
  coverOf,
  decisions,
  itemsOf,
  toLookUp,
} from './photo-view';
import { base64Of, draw, jpegOf } from './picture';

const SAID: Readonly<Record<PhotoReply['outcome'], string>> = {
  read: '',
  nothing: 'Nothing was read in this photo. Key in the form below.',
  off: 'The photo reader is off at this hospital. Key in the form below.',
  over_budget: 'The photo reader has reached its limit for today. Key in the form below.',
  unavailable: 'The photo reader gave no answer. Key in the form below, or send the photo again.',
};
const TIME_LIMIT = 90_000;
/** Where the name stands on the G.O. form; the person moves it to where it is in this photo. */
const FIRST_COVER: Cover = { x: 8, y: 4, w: 42, h: 5 };

/**
 * A photo of the paper form becomes proposals (ADR 0051). The person covers the name, sees the picture that is sent, and answers
 * every proposal. Only then is it in the form. The written zone is never read.
 */
@Component({
  selector: 'th-paper-photo',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './paper-photo.html',
  styleUrl: './paper-photo.css',
})
export class PaperPhoto {
  readonly #http = inject(HttpClient);
  readonly #focus = keepFocus();
  protected readonly canvas = viewChild<ElementRef<HTMLCanvasElement>>('picture');
  /** Counts the photos, so a late answer cannot belong to a newer one. */
  #asked = 0;
  #from: { x: number; y: number } | null = null;

  /** One confirmed item, to put in the form. */
  readonly confirmed = output<Item>();
  /** The person says that this one is wrong: they type it from the paper. */
  readonly refused = output<Item>();

  protected readonly allowed = signal(false);
  protected readonly examples = signal(false);
  protected readonly photo = signal<ImageBitmap | null>(null);
  /** An example is sent as it is: its name is covered already, and its recorded answer belongs to exactly this file. */
  protected readonly example = signal<Blob | null>(null);
  protected readonly cover = signal<Cover>(FIRST_COVER);
  protected readonly reading = signal(false);
  protected readonly told = signal<string | null>(null);
  protected readonly reply = signal<PhotoReply | null>(null);
  protected readonly large = signal(false);
  readonly #answers = signal<ReadonlyMap<string, boolean>>(new Map());

  protected readonly items = computed(() => (this.reply() ? itemsOf(this.reply()!) : []));
  protected readonly lookUp = computed(() => (this.reply() ? toLookUp(this.reply()!) : []));
  /** What still needs an answer. The form is not saved before this is zero. */
  readonly open = computed(() => this.items().filter((i) => !this.#answers().has(i.id)).length);
  /** The call to store with the entry: only when a reading reached the form. */
  readonly callId = computed(() =>
    [...this.#answers().values()].some(Boolean) ? (this.reply()?.callId ?? null) : null,
  );
  protected readonly sides = [
    ['x', 'Left edge'],
    ['y', 'Top edge'],
    ['w', 'Width'],
    ['h', 'Height'],
  ] as const;

  constructor() {
    this.#http
      .get<{
        features: { feature: string; enabled: boolean }[];
        paperPhoto?: { allowed: boolean; examples: boolean };
      }>(`${API_BASE}/ai/features`)
      .subscribe({
        next: (r) => {
          const on = r.features.some((f) => f.feature === 'paper-photo' && f.enabled);
          this.allowed.set(on && !!r.paperPhoto?.allowed);
          this.examples.set(!!r.paperPhoto?.examples);
        },
        // Without the reader the form is what it always was.
        error: () => this.allowed.set(false),
      });
    effect(() => {
      const [canvas, photo] = [this.canvas()?.nativeElement, this.photo()];
      if (canvas && photo) draw(canvas, photo, this.example() ? null : this.cover());
    });
  }

  /** The next form of the pile. */
  reset(): void {
    this.#asked++;
    this.photo()?.close();
    this.photo.set(null);
    this.example.set(null);
    this.reply.set(null);
    this.told.set(null);
    this.reading.set(false);
    this.large.set(false);
    this.#answers.set(new Map());
  }

  /** From the form's save step: lead the person to what is still open. */
  remind(): void {
    this.#focus.to('#pp-review');
  }

  protected answer(item: Item): boolean | undefined {
    return this.#answers().get(item.id);
  }

  protected async choose(e: Event): Promise<void> {
    const input = e.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (file) await this.#show(file, false);
  }

  protected async tryExample(n: number): Promise<void> {
    try {
      const reply = await fetch(`paper-examples/example-${n}.jpg`);
      if (!reply.ok) throw new Error('no example');
      await this.#show(await reply.blob(), true);
    } catch {
      this.told.set('The example could not be loaded. Try again.');
    }
  }

  async #show(file: Blob, example: boolean): Promise<void> {
    this.reset();
    const asked = this.#asked;
    try {
      const photo = await createImageBitmap(file);
      if (asked !== this.#asked) return photo.close();
      this.cover.set(FIRST_COVER);
      this.example.set(example ? file : null);
      this.photo.set(photo);
      this.#focus.to('#pp-title');
    } catch {
      this.told.set('This file is no photo that the browser can open. Take a JPEG or PNG.');
    }
  }

  protected move(side: keyof Cover, e: Event): void {
    const value = Number((e.target as HTMLInputElement).value);
    this.cover.update((c) => ({ ...c, [side]: value }));
  }

  #at(e: PointerEvent): { x: number; y: number } {
    const box = (e.currentTarget as HTMLElement).getBoundingClientRect();
    return {
      x: ((e.clientX - box.left) / box.width) * 100,
      y: ((e.clientY - box.top) / box.height) * 100,
    };
  }

  protected press(e: PointerEvent): void {
    if (this.example() || this.reply() || this.reading() || e.button !== 0) return;
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    this.#from = this.#at(e);
  }

  protected drag(e: PointerEvent): void {
    if (!this.#from) return;
    const next = coverOf(this.#from, this.#at(e));
    // A tap is no new cover: the old one stays.
    if (next.w > 1 && next.h > 0.5) this.cover.set(next);
  }

  protected release(): void {
    this.#from = null;
  }

  protected async send(): Promise<void> {
    const canvas = this.canvas()?.nativeElement;
    if (!canvas || this.reading()) return;
    const asked = this.#asked;
    this.reading.set(true);
    this.told.set(null);
    try {
      const picture = this.example() ?? (await jpegOf(canvas));
      if (asked !== this.#asked) return;
      if (!picture) {
        this.told.set('The photo is too large, also when made smaller. Take it again from nearer.');
        return;
      }
      const photo = await base64Of(picture);
      const reply = await firstValueFrom(
        this.#http
          .post<PhotoReply>(`${API_BASE}/paper/photo/read`, { photo })
          .pipe(timeout(TIME_LIMIT)),
      );
      if (asked !== this.#asked) return;
      if (reply.outcome === 'read') {
        this.reply.set(reply);
        this.#focus.to('#pp-review');
      } else this.told.set(SAID[reply.outcome]);
    } catch (err) {
      if (asked === this.#asked) this.told.set(failureText(err));
    } finally {
      if (asked === this.#asked) this.reading.set(false);
    }
  }

  protected say(item: Item, right: boolean): void {
    if (this.#answers().has(item.id)) return;
    this.#answers.update((a) => new Map([...a, [item.id, right]]));
    (right ? this.confirmed : this.refused).emit(item);
    const next = this.items().find((i) => !this.#answers().has(i.id));
    if (next) this.#focus.to(`#pp-yes-${next.id}`);
    else {
      this.#focus.to('#pp-review');
      this.#record();
    }
  }

  /** What was right and wrong, for the measured quality. The form does not wait for it. */
  #record(): void {
    const reply = this.reply()!;
    const fields = decisions(this.items(), this.#answers());
    this.#http
      .post(`${API_BASE}/ai/calls/${reply.callId}/reviews`, { fields })
      .subscribe({ error: () => undefined });
  }
}
