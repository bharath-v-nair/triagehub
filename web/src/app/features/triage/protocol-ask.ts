import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { Icon } from '../../ui/icon';

type Reply = Schemas['ProtocolReply'];

const MAX_CHARS = 300;

/** Shown when the server cannot be reached: the same words as the server's own "unavailable" (ADR 0031). */
const UNREACHABLE = 'Protocol help is unavailable. Use the printed chart.';
const SIGNED_OUT = 'Sign in again to ask the protocol.';
const BAD_QUESTION = 'Type a question of up to 300 characters.';

/** A 400 carries the server's own sentence; anything else falls back to the same words. */
function badQuestion(err: unknown): string {
  const title = (err as HttpErrorResponse).error?.title;
  return typeof title === 'string' && title.length > 0 ? title : BAD_QUESTION;
}

/**
 * "Ask the protocol" (AI2, ADR 0031): a button beside the triage form, never in its path. The answer shows its
 * word-for-word quotes and their sources first; every other outcome is the server's own sentence. Nothing here changes
 * a zone, and a failure is a message, so triage carries on without it.
 */
@Component({
  selector: 'th-protocol-ask',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  host: { '(document:keydown.escape)': 'close()' },
  template: `
    <button type="button" class="btn btn-outline btn-block" data-ask-open (click)="show()">
      <svg thIcon="book"></svg>
      Ask the protocol
    </button>

    @if (open()) {
      <div class="backdrop"></div>
      <div
        class="dialog ask"
        role="dialog"
        aria-modal="true"
        aria-labelledby="pa-title"
        aria-describedby="pa-desc"
        (keydown.tab)="trap($event)"
        (keydown.shift.tab)="trap($event)"
      >
        <div class="pa-head">
          <h2 id="pa-title">Ask the protocol</h2>
          <button type="button" class="btn btn-ghost pa-close" aria-label="Close" (click)="close()">
            <svg thIcon="close"></svg>
          </button>
        </div>
        <p id="pa-desc" class="hint">
          Answers come only from G.O. 998, the ED procedures and the app guide, with the exact lines
          they rest on. Not for doses, treatment or one patient's zone.
        </p>

        <form class="pa-form" (submit)="send($event)">
          <label class="sr-only" for="pa-q">Your question</label>
          <textarea
            #box
            id="pa-q"
            class="input pa-q"
            rows="2"
            placeholder="How often do I re-triage a Yellow patient?"
            aria-describedby="pa-count"
            [attr.aria-invalid]="tooLong() ? 'true' : null"
            [value]="question()"
            (input)="question.set(value($event))"
          ></textarea>
          <div class="pa-row">
            <span id="pa-count" class="hint num" [class.over]="tooLong()">
              @if (tooLong()) {
                Shorten to {{ max }} characters ·
              }
              {{ length() }} / {{ max }}
            </span>
            <button type="submit" class="btn btn-primary" data-ask-send [disabled]="!canSend()">
              {{ busy() ? 'Looking…' : 'Ask' }}
            </button>
          </div>
        </form>

        <div class="pa-result" aria-live="polite" [attr.aria-busy]="busy()">
          @if (busy()) {
            <p class="hint" data-busy>Looking in the protocol…</p>
          } @else if (reply(); as r) {
            @if (r.outcome === 'answered') {
              @for (c of r.citations; track $index) {
                <figure class="pa-cite">
                  <blockquote>{{ c.quote }}</blockquote>
                  <figcaption>
                    <span data-source>{{ c.document }} › {{ c.section }}</span>
                    @if (c.sample) {
                      <span class="pa-sample" data-sample
                        >Sample procedure, not a hospital document</span
                      >
                    }
                  </figcaption>
                </figure>
              }
              <p class="pa-answer" data-answer>{{ r.answer }}</p>
              <p class="hint">
                The lines above are checked word for word against the documents.
                @if (r.cacheHit) {
                  Saved answer.
                }
              </p>
            } @else {
              <div class="alert" [attr.data-tone]="tone(r)" data-message>
                <svg [thIcon]="tone(r) === 'info' ? 'info' : 'alert'"></svg>
                <p>{{ r.message }}</p>
              </div>
            }
          } @else if (failure(); as f) {
            <div class="alert" data-tone="warning" data-message>
              <svg thIcon="alert"></svg>
              <p>{{ f }}</p>
            </div>
          }
        </div>
      </div>
    }
  `,
  styleUrl: './protocol-ask.css',
})
export class ProtocolAsk {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  #opener: HTMLElement | null = null;
  private readonly box = viewChild<ElementRef<HTMLTextAreaElement>>('box');

  protected readonly max = MAX_CHARS;
  protected readonly open = signal(false);
  protected readonly question = signal('');
  protected readonly busy = signal(false);
  protected readonly reply = signal<Reply | null>(null);
  protected readonly failure = signal<string | null>(null);

  protected readonly length = computed(() => this.question().trim().length);
  protected readonly tooLong = computed(() => this.length() > MAX_CHARS);
  protected readonly canSend = computed(() => !this.busy() && this.length() > 0 && !this.tooLong());

  protected show(): void {
    this.#opener = document.activeElement as HTMLElement | null;
    this.open.set(true);
    // After the dialog is drawn: a microtask runs before the box exists.
    afterNextRender(() => this.box()?.nativeElement.focus(), { injector: this.#injector });
  }

  protected close(): void {
    if (!this.open()) return;
    this.open.set(false);
    this.#opener?.focus();
    this.#opener = null;
  }

  /** Keeps Tab inside the open dialog (aria-modal): from the last control back to the first, and the reverse. */
  protected trap(e: Event): void {
    const k = e as KeyboardEvent;
    const dialog = k.currentTarget as HTMLElement;
    const items = [...dialog.querySelectorAll<HTMLElement>('button:not([disabled]), textarea')];
    if (items.length === 0) return;
    const [first, last] = [items[0], items[items.length - 1]];
    if (k.shiftKey && document.activeElement === first) {
      k.preventDefault();
      last.focus();
    } else if (!k.shiftKey && document.activeElement === last) {
      k.preventDefault();
      first.focus();
    }
  }

  protected value(e: Event): string {
    return (e.target as HTMLTextAreaElement).value;
  }

  /** A refusal names who to ask (information); anything that leaves the nurse without an answer is a warning. */
  protected tone(r: Reply): 'info' | 'warning' {
    return r.outcome === 'refused' || r.outcome === 'not_found' ? 'info' : 'warning';
  }

  protected async send(e: Event): Promise<void> {
    e.preventDefault();
    if (!this.canSend()) return;
    this.busy.set(true);
    this.reply.set(null);
    this.failure.set(null);
    try {
      this.reply.set(
        await firstValueFrom(
          this.#http.post<Reply>(`${API_BASE}/ai/protocol/ask`, {
            question: this.question().trim(),
          }),
        ),
      );
    } catch (err) {
      const status = err instanceof HttpErrorResponse ? err.status : 0;
      this.failure.set(
        status === 401 || status === 403
          ? SIGNED_OUT
          : status === 400
            ? badQuestion(err)
            : UNREACHABLE,
      );
    } finally {
      this.busy.set(false);
    }
  }
}
