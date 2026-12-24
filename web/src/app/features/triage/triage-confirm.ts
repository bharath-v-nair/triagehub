import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import type { ConfirmedZone, Sex } from './triage-command';

const SEX: Record<Sex, string> = {
  male: 'Male',
  female: 'Female',
  other: 'Other',
  unknown: 'Not sure',
};

/**
 * The confirm-patient step (hazard H8, review S23): the only way to a save. It shows who is being saved under which
 * token, the zone, which rule version suggested what, and who is triaging (ADR 0022), so a wrong patient, a wrong zone
 * or the wrong person signed in is caught before anything is queued.
 */
@Component({
  selector: 'th-triage-confirm',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ZoneChip],
  template: `
    <div class="backdrop"></div>
    <div
      class="dialog confirm"
      role="dialog"
      aria-modal="true"
      aria-labelledby="cp-title"
      aria-describedby="cp-desc"
    >
      @if (practice()) {
        <p class="cp-practice">Practice: this is not a real patient.</p>
      }
      <h2 id="cp-title">Confirm patient before saving</h2>
      <p id="cp-desc" class="hint">
        Ask the patient's name and age, and match the token on their slip or wristband.
      </p>
      <div class="cp-card">
        <span class="cp-tok num" data-identity="token">{{ token() }}</span>
        <p class="cp-name" data-identity="name">
          {{ identity().name || 'Name not on this tablet' }}
        </p>
        <p class="cp-meta">
          <span data-identity="sex">{{ sex() }}</span> ·
          <span data-identity="age">{{ identity().age }} {{ identity().ageUnit }}</span>
        </p>
      </div>
      <dl class="cp-facts">
        <dt>Saving as</dt>
        <dd>
          <th-zone-chip [zone]="zone()" size="lg" />
          @if (rulesNo() !== null && suggested() === zone()) {
            <span class="cp-rules">matches rules v{{ rulesNo() }}</span>
          }
        </dd>
        @if (rulesNo() !== null && suggested() !== zone()) {
          <dt>Rules v{{ rulesNo() }} suggested</dt>
          <dd><th-zone-chip [zone]="suggested()" /></dd>
        }
      </dl>
      @if (triagedBy()) {
        <p class="cp-by">{{ triagedBy() }}</p>
      }
      @if (error(); as why) {
        <p class="field-error" role="alert">{{ why }}</p>
      }
      <div class="cp-actions">
        <button
          type="button"
          class="btn btn-outline btn-lg"
          [disabled]="busy()"
          (click)="no.emit()"
        >
          No, wrong patient
        </button>
        <button
          type="button"
          class="btn btn-primary btn-lg"
          [disabled]="busy()"
          (click)="yes.emit()"
        >
          {{ practice() ? 'Yes, check my answer' : 'Yes, save triage' }} · {{ word(zone()) }}
        </button>
      </div>
    </div>
  `,
  styleUrl: './triage-confirm.css',
})
export class TriageConfirm {
  readonly token = input.required<string>();
  readonly identity = input.required<{
    name: string;
    age: string;
    ageUnit: string;
    sex: Sex | null;
  }>();
  readonly zone = input.required<ConfirmedZone>();
  readonly suggested = input<string | null>(null);
  readonly rulesNo = input<number | null>(null);
  /** "Triaged by Dr Anil K" / "Triaged by Nurse Asha R". */
  readonly triagedBy = input('');
  readonly busy = input(false);
  /** Why the save did not work. Shown here: the form behind this step is dimmed and inert. */
  readonly error = input<string | null>(null);
  /** Training mode (ADR 0043): this step covers the screen's practice band, so it says it itself. */
  readonly practice = input(false);
  readonly yes = output<void>();
  readonly no = output<void>();
  protected readonly word = zoneWord;

  protected sex(): string {
    const s = this.identity().sex;
    return s ? SEX[s] : '';
  }
}
