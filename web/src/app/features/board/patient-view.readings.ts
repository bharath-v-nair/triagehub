import { ChangeDetectionStrategy, Component, input, signal } from '@angular/core';
import type { Schemas } from '../../core/api/api';
import { Icon } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import type { Reading, ReadingGroup } from './patient-view.vitals';

/** An earlier triage as one line: its time, zone and readings, flagged ones first. */
export interface EarlierTriage {
  id: string;
  time: string;
  zone: Schemas['Zone'] | null | undefined;
  /** The zone a nurse chose when they lowered Red; the triage counts as Red (ADR 0023). */
  nurseZone?: string | null;
  line: Reading[];
  remark: string | null | undefined;
}

/**
 * The latest triage's readings as the primary survey (A → E, then pregnancy and injury when they apply), abnormal
 * values marked with icon + word + the rule's limit; the earlier triages fold away under it. Projected content (the
 * triage's own checks) sits between the two.
 */
@Component({
  selector: 'th-patient-readings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip],
  templateUrl: './patient-view.readings.html',
  styleUrl: './patient-view.readings.css',
})
export class PatientReadings {
  readonly groups = input.required<ReadingGroup[]>();
  /** False when no rule version is at hand: nothing can be marked abnormal, and the panel says so (fail safe). */
  readonly flagged = input.required<boolean>();
  readonly earlier = input<EarlierTriage[]>([]);
  protected readonly showEarlier = signal(false);
  protected readonly zoneWord = zoneWord;
}
