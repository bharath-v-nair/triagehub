import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { firstValueFrom, timeout } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { uuidv7 } from '../../core/ids/uuidv7';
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
import type { Draft } from './paper-view';
import { base64Of, draw, isBlurred, jpegOf } from './picture';

const SAID: Readonly<Record<PhotoReply['outcome'], string>> = {
  read: '',
  nothing: 'Nothing was read in this photo. Key in the form below.',
  off: 'The photo reader is off at this hospital. Key in the form below.',
  over_budget: 'The photo reader has reached its limit for today. Key in the form below.',
  unavailable: 'The photo reader gave no answer. Key in the form below, or send the photo again.',
};
/** On a blurred form the model made up normal-looking values and marked none of them, so such a photo is not sent (ADR 0051). */
const BLURRED =
  'This photo is too blurred or too small to be read safely. Take it again: hold the phone still, near the form, in good light. Or key in the form below.';
const TIME_LIMIT = 90_000;
/** Only for the keyboard: a cover to move with the sliders. */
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
  #from: { x: number; y: number; before: readonly Cover[] } | null = null;

  /** One confirmed item, to put in the form. */
  readonly confirmed = output<Item>();
  /** Take a confirmed item out of the form again. */
  readonly undone = output<Item>();
  /** What the form says now for an item, when it is something else. */
  readonly typed = input<(item: Item) => string>(() => '');

  protected readonly allowed = signal(false);
  protected readonly examples = signal(false);
  protected readonly photo = signal<ImageBitmap | null>(null);
  /** An example is sent as it is: its name is covered already, and its recorded answer belongs to exactly this file. */
  protected readonly example = signal<Blob | null>(null);
  /** None at the start: a box at a guessed place would look like a name that is covered. */
  protected readonly covers = signal<readonly Cover[]>([]);
  /** While it is off, a finger moves the picture. */
  protected readonly drawing = signal(true);
  protected readonly removing = signal(false);
  protected readonly reading = signal(false);
  protected readonly told = signal<string | null>(null);
  protected readonly reply = signal<PhotoReply | null>(null);
  protected readonly large = signal(false);
  readonly #answers = signal<ReadonlyMap<string, boolean>>(new Map());

  protected readonly items = computed(() => (this.reply() ? itemsOf(this.reply()!) : []));
  protected readonly lookUp = computed(() => (this.reply() ? toLookUp(this.reply()!) : []));
  /** What still needs an answer. The form is not saved before this is zero. */
  readonly open = computed(() => this.items().filter((i) => !this.#answers().has(i.id)).length);
  protected readonly right = computed(
    () => this.items().filter((i) => this.#answers().get(i.id)).length,
  );
  protected readonly wrong = computed(() =>
    this.items().filter((i) => this.#answers().get(i.id) === false),
  );
  protected readonly covering = computed(
    () => !!this.photo() && !this.example() && !this.reply() && !this.reading(),
  );
  /**
   * The call to store with the entry. It stays when the photo is removed or every reading was wrong: the person has seen the
   * readings, so this entry is not one keyed from the paper alone.
   */
  readonly callId = signal<string | null>(null);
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
      if (canvas && photo) draw(canvas, photo, this.covers());
    });
  }

  /** The next form of the pile. */
  reset(): void {
    this.callId.set(null);
    this.#clear();
  }

  #clear(): void {
    this.#asked++;
    this.photo()?.close();
    this.photo.set(null);
    this.example.set(null);
    this.reply.set(null);
    this.told.set(null);
    this.reading.set(false);
    this.large.set(false);
    this.covers.set([]);
    this.drawing.set(true);
    this.removing.set(false);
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
    this.#clear();
    const asked = this.#asked;
    let photo: ImageBitmap | undefined;
    try {
      photo = await createImageBitmap(file);
      if (asked !== this.#asked) return photo.close();
      if (isBlurred(photo)) {
        photo.close();
        this.told.set(BLURRED);
        return;
      }
      this.example.set(example ? file : null);
      this.photo.set(photo);
      this.#focus.to('#pp-title');
    } catch {
      photo?.close();
      this.told.set('This file is no photo that the browser can open. Take a JPEG or PNG.');
    }
  }

  /** The confirmed values leave the form with the photo: they may belong to another paper. */
  protected remove(): void {
    if (this.right() && !this.removing()) {
      this.removing.set(true);
      this.#focus.to('#pp-remove');
      return;
    }
    for (const item of this.items()) if (this.answer(item)) this.undone.emit(item);
    this.#clear();
    this.#focus.to('#pp-title');
  }

  protected addCover(): void {
    this.covers.update((c) => [...c, FIRST_COVER]);
  }

  protected undoCover(): void {
    this.covers.update((c) => c.slice(0, -1));
  }

  protected move(side: keyof Cover, e: Event): void {
    const value = Number((e.target as HTMLInputElement).value);
    this.covers.update((c) => [...c.slice(0, -1), { ...c.at(-1)!, [side]: value }]);
  }

  #at(e: PointerEvent): { x: number; y: number } {
    const box = (e.currentTarget as HTMLElement).getBoundingClientRect();
    return {
      x: ((e.clientX - box.left) / box.width) * 100,
      y: ((e.clientY - box.top) / box.height) * 100,
    };
  }

  protected press(e: PointerEvent): void {
    if (!this.covering() || !this.drawing() || e.button !== 0) return;
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    this.#from = { ...this.#at(e), before: this.covers() };
  }

  protected drag(e: PointerEvent): void {
    if (!this.#from) return;
    const next = coverOf(this.#from, this.#at(e));
    // A tap is no cover.
    if (next.w > 1 && next.h > 0.5) this.covers.set([...this.#from.before, next]);
  }

  protected release(): void {
    this.#from = null;
  }

  protected async send(): Promise<void> {
    const canvas = this.canvas()?.nativeElement;
    if (!canvas || this.reading() || !(this.example() || this.covers().length)) return;
    const asked = this.#asked;
    this.reading.set(true);
    this.told.set('Reading the photo. This can take a minute.');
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
        this.callId.set(reply.callId);
        this.told.set(null);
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
    if (right) this.confirmed.emit(item);
    const next = this.items().find((i) => !this.#answers().has(i.id));
    // The row, not its button: a second Enter must not confirm a reading that nobody has looked at.
    this.#focus.to(next ? `#pp-item-${next.id}` : '#pp-review');
  }

  protected change(item: Item): void {
    if (this.answer(item)) this.undone.emit(item);
    this.#answers.update((a) => new Map([...a].filter(([id]) => id !== item.id)));
    this.#focus.to(`#pp-item-${item.id}`);
  }

  /** What was right and wrong, for the measured quality. Sent once, when the form is saved; the form does not wait for it. */
  record(draft: Draft): void {
    const reply = this.reply();
    if (!reply || !this.items().length) return;
    const fields = decisions(this.items(), this.#answers(), draft);
    this.#http
      .post(
        `${API_BASE}/ai/calls/${reply.callId}/reviews`,
        { fields },
        { headers: { 'Idempotency-Key': uuidv7() } },
      )
      .subscribe({ error: () => undefined });
  }
}
