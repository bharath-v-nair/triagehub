import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterNextRender,
  input,
  model,
  viewChild,
} from '@angular/core';

const DIGITS = ['1', '2', '3', '4', '5', '6', '7', '8', '9'];

/**
 * A 4-digit PIN entry: dots plus an on-screen keypad (gloved taps on a tablet), backed by a real, visually hidden input
 * so a desk keyboard and screen readers work too. `inputmode="none"` keeps the tablet's own keyboard from covering it.
 */
@Component({
  selector: 'th-pin-pad',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <label class="sr-only" [for]="inputId()">{{ label() }}</label>
    <input
      #field
      class="sr-only"
      [id]="inputId()"
      type="password"
      inputmode="none"
      maxlength="4"
      autocomplete="off"
      [attr.aria-describedby]="describedBy() || null"
      [value]="value()"
      (input)="typed($event)"
    />
    <div class="flex justify-center">
      <div
        class="pin-dots"
        role="img"
        [class.error]="error()"
        [attr.aria-label]="value().length + ' of 4 digits entered'"
      >
        @for (i of slots; track i) {
          <span [class.on]="i < value().length"></span>
        }
      </div>
    </div>
    <!-- An error for this PIN goes here, between the dots and the keypad, where the eye already is. -->
    <ng-content />
    <div class="keypad mt-6" role="group" aria-label="PIN keypad" [class.opacity-40]="disabled()">
      @for (d of digits; track d) {
        <button type="button" class="key" [disabled]="disabled()" (click)="press(d)">
          {{ d }}
        </button>
      }
      <button type="button" class="key key-action" [disabled]="disabled()" (click)="set('')">
        Clear
      </button>
      <button type="button" class="key" [disabled]="disabled()" (click)="press('0')">0</button>
      <button
        type="button"
        class="key key-action"
        aria-label="Delete last digit"
        [disabled]="disabled()"
        (click)="set(value().slice(0, -1))"
      >
        <svg
          viewBox="0 0 24 24"
          class="w-6 h-6 mx-auto"
          aria-hidden="true"
          fill="none"
          stroke="currentColor"
          stroke-width="2"
          stroke-linecap="round"
          stroke-linejoin="round"
        >
          <path d="M21 5H9l-6 7 6 7h12a1 1 0 0 0 1-1V6a1 1 0 0 0-1-1Z" />
          <path d="m12 9 6 6M18 9l-6 6" />
        </svg>
      </button>
    </div>
  `,
  styles: `
    :host {
      display: block;
    }
    .pin-dots {
      display: inline-flex;
      padding: 0.5rem 0.75rem;
      border-radius: var(--radius);
    }
    .pin-dots.error {
      outline: 2px solid var(--destructive);
      outline-offset: 4px;
    }
    :host:focus-within .pin-dots {
      outline: 2px solid var(--ring);
      outline-offset: 4px;
    }
  `,
})
export class PinPad {
  readonly value = model('');
  readonly label = input('PIN');
  readonly inputId = input('pin');
  readonly describedBy = input('');
  readonly disabled = input(false);
  /** The last PIN was wrong: the dots get an error outline (the message itself is projected). */
  readonly error = input(false);

  protected readonly digits = DIGITS;
  protected readonly slots = [0, 1, 2, 3];
  private readonly field = viewChild.required<ElementRef<HTMLInputElement>>('field');

  constructor() {
    afterNextRender(() => this.focus());
  }

  focus(): void {
    this.field().nativeElement.focus();
  }

  protected press(d: string): void {
    if (this.value().length < 4) this.set(this.value() + d);
  }

  protected set(v: string): void {
    this.value.set(v);
    this.field().nativeElement.value = v;
    this.focus();
  }

  protected typed(e: Event): void {
    const el = e.target as HTMLInputElement;
    const digits = el.value.replace(/\D/g, '').slice(0, 4);
    el.value = digits;
    this.value.set(digits);
  }
}
