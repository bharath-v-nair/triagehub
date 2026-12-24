import { Injectable, signal } from '@angular/core';
import { type Draft, type Entry, touched } from './handover-view';

/**
 * The handover in work, in the memory of this page only. A tablet locks after two minutes, and the lock takes the screen
 * away: the same person finds the work again after the PIN. Another person never does (see HandoverScreen).
 */
@Injectable({ providedIn: 'root' })
export class HandoverWork {
  owner: string | null = null;
  readonly draft = signal<Draft | null>(null);
  readonly entries = signal<ReadonlyMap<string, Entry>>(new Map());
  readonly closedLeft = signal<readonly string[]>([]);
  /** Patients and items that are not as the person first saw them. */
  readonly changed = signal<ReadonlySet<string>>(new Set());
  /** What no longer fits the records: shown, so that nothing a person wrote or ticked disappears without a word. */
  readonly lost = signal<readonly string[]>([]);

  started(): boolean {
    return !!this.closedLeft().length || [...this.entries().values()].some(touched);
  }

  clear(owner: string | null = null): void {
    this.owner = owner;
    this.draft.set(null);
    this.entries.set(new Map());
    this.closedLeft.set([]);
    this.changed.set(new Set());
    this.lost.set([]);
  }
}
