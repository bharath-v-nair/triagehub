import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  type OnInit,
  computed,
  inject,
  input,
  output,
} from '@angular/core';
import { ScreenPairing, type ScreenKind, spaced } from './pairing';

const POLL_MS = 3_000;
/** After a refusal or no answer. The server allows 10 such requests a minute for the whole network address. */
const RETRY_MS = 30_000;
/** The browser may not have kept the credential; a used code helps nobody, so ask for a new one. */
const MAX_PAIRED = 5;

/**
 * The code of a TV that is not paired yet (the waiting-room display and the staff wall board): shown large, with the
 * screen's own words below it. It asks for a code when it appears and polls until an admin has typed it. The screen around it
 * sets `--code-size`.
 */
@Component({
  selector: 'th-tv-pairing',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (code(); as c) {
      <p class="code" data-testid="pairing-code">{{ c }}</p>
      <ng-content />
    } @else if (pairing.state() === 'failed') {
      <p role="alert">
        Staff: no code yet, the server did not give one. Check the network. This screen asks again
        every 30 seconds.
      </p>
    } @else {
      <p role="status">Getting a pairing code…</p>
    }
  `,
  styles: `
    :host {
      display: contents;
    }
    p {
      margin: 0;
    }
    .code {
      font-family: var(--font-mono);
      font-size: var(--code-size);
      font-weight: 600;
      letter-spacing: 0.12em;
      line-height: 1;
      color: var(--foreground);
    }
  `,
})
export class TvPairing implements OnInit {
  readonly kind = input.required<ScreenKind>();
  /** The TV holds its credential now. Said again on each poll until the screen has moved on. */
  readonly paired = output<void>();
  protected readonly pairing = new ScreenPairing(inject(HttpClient), () => this.kind());
  protected readonly code = computed(() => spaced(this.pairing.code() ?? ''));
  readonly #destroy = inject(DestroyRef);

  ngOnInit(): void {
    let gone = false;
    let busy = false;
    let askedAt = Date.now();
    let said = 0;
    // One request at a time, so a slow poll and an expiry never start two pairings (the code would change while typed).
    const run = (request: () => Promise<unknown>) => {
      busy = true;
      void request().finally(() => (busy = false));
    };
    run(() => this.pairing.start());
    const timer = setInterval(() => {
      const state = this.pairing.state();
      if (busy) return;
      if (state === 'paired') {
        if (++said < MAX_PAIRED) this.paired.emit();
        else {
          said = 0;
          run(() => this.pairing.start());
        }
      } else if (state === 'waiting')
        run(async () => {
          if ((await this.pairing.poll()) && !gone) this.paired.emit();
          askedAt = Date.now();
        });
      else if (Date.now() - askedAt >= RETRY_MS) {
        askedAt = Date.now();
        run(() => this.pairing.start());
      }
    }, POLL_MS);
    this.#destroy.onDestroy(() => {
      gone = true;
      clearInterval(timer);
    });
  }
}
