import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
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
import { firstValueFrom, lastValueFrom, fromEvent, takeUntil } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import type { Schemas } from '../../core/api/api';
import { hasAnyRole } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';
import { CommandService } from '../../core/sync/command.service';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { TriageForm } from '../triage/triage-form';
import {
  BY_PERSON,
  CHECK_REQUESTS,
  type NetworkCheck,
  type PracticeCase,
  PracticeCommands,
  asPatient,
  differenceLines,
  measure,
  whyNot,
} from './practice';

type RuleVersion = Schemas['RuleVersion'] & Record<string, unknown>;

/**
 * S17 training mode (ADR 0043): made-up patients on the real triage form, scored by the rules in effect, and the connection
 * check of this device. The form's save is replaced for this screen only (PracticeCommands), so nothing here can reach the
 * board, the queue of unsent work or the server's patient tables.
 */
@Component({
  selector: 'th-training-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, Icon, ZoneChip, TriageForm],
  providers: [PracticeCommands, { provide: CommandService, useExisting: PracticeCommands }],
  templateUrl: './training-screen.html',
  styleUrl: './training-screen.css',
})
export class TrainingScreen {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #commands = inject(PracticeCommands);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly form = viewChild(TriageForm);

  protected readonly requests = CHECK_REQUESTS;
  protected readonly triager = hasAnyRole(this.#session.session(), ['Nurse', 'Doctor']);
  protected readonly state = signal<'loading' | 'ok' | 'error'>('loading');
  protected readonly cases = signal<PracticeCase[]>([]);
  protected readonly rules = signal<RuleVersion | null>(null);
  protected readonly canCheck = signal(false);
  protected readonly lastCheck = signal<NetworkCheck | null>(null);
  protected readonly checking = signal<number | null>(null);
  protected readonly checkError = signal<string | null>(null);
  protected readonly loadError = signal('');

  protected readonly open = signal<PracticeCase | null>(null);
  protected readonly patient = computed(() => {
    const c = this.open();
    return c ? asPatient(c) : null;
  });
  protected readonly unit = computed(() => this.#session.session()?.temperatureUnit ?? 'F');
  protected readonly passed = computed(() => this.cases().filter((c) => c.passed).length);
  protected readonly next = computed(() => this.cases().find((c) => !c.passed) ?? null);
  protected readonly result = this.#commands.result;
  readonly #labels = computed(
    () =>
      new Map(
        ((this.rules()?.['rules'] ?? []) as { id: string; label: string }[]).map((r) => [
          r.id,
          r.label.replace(/^\d+\.\s*/, ''),
        ]),
      ),
  );
  protected readonly differences = computed(() =>
    differenceLines(this.result()?.differences ?? [], (id) => this.#labels().get(id) ?? id),
  );
  /** The rules that decided the expected zone, not every rule that fired. */
  protected readonly reasons = computed(() => {
    const r = this.result();
    const list = (this.rules()?.['rules'] ?? []) as {
      id: string;
      zone?: string;
      effect?: string;
    }[];
    return list
      .filter(
        (x) => x.effect === 'zone' && x.zone === r?.expectedZone && r?.firedRules.includes(x.id),
      )
      .map((x) => this.#labels().get(x.id)!);
  });

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.state.set('loading');
    try {
      const [practice, rules] = await Promise.all([
        firstValueFrom(
          this.#http.get<Schemas['Practice']>(`${API_BASE}/training/practice`, BY_PERSON),
        ),
        this.triager
          ? firstValueFrom(this.#http.get<RuleVersion>(`${API_BASE}/rules/active`))
          : Promise.resolve(null),
      ]);
      this.cases.set(practice.cases);
      this.canCheck.set(practice.canCheck);
      this.lastCheck.set(practice.lastCheck);
      this.rules.set(rules);
      this.state.set('ok');
    } catch (err) {
      this.loadError.set(whyNot(err, 'Practice needs the network.'));
      this.state.set('error');
    }
  }

  protected start(c: PracticeCase): void {
    // The patient whose form is open: nothing to change, so nothing to ask. After a result it starts again.
    if (this.open()?.id === c.id && !this.result()) return;
    // A half-filled form is never wiped without a question.
    if (this.form()?.mayLeave() === false) return;
    this.result.set(null);
    this.#commands.caseId.set(c.id);
    // A copy, so "Try again" on the same patient also starts from an empty form.
    this.open.set({ ...c });
  }

  protected scored(): void {
    const id = this.open()?.id;
    if (this.result()?.passed)
      this.cases.update((all) => all.map((c) => (c.id === id ? { ...c, passed: true } : c)));
    this.#focus('#tr-result');
  }

  protected close(): void {
    const id = this.open()?.id;
    this.open.set(null);
    this.result.set(null);
    this.#focus(`[data-case="${id}"]`);
  }

  /** The pane that held the focus is gone: it moves to what took its place. */
  #focus(selector: string): void {
    afterNextRender(() => this.#host.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this.#injector,
    });
  }

  protected who(c: PracticeCase): string {
    const sex = c.sex === 'male' ? 'Man' : 'Woman';
    const young = c.ageUnit === 'months' || c.age < 13;
    return `${young ? (c.sex === 'male' ? 'Boy' : 'Girl') : sex}, ${c.age} ${c.ageUnit}`;
  }

  protected async check(): Promise<void> {
    if (this.checking() !== null) return;
    this.checking.set(0);
    this.checkError.set(null);
    try {
      const measured = await measure(
        (abort) =>
          lastValueFrom(
            this.#http.get(`${API_BASE}/session`).pipe(takeUntil(fromEvent(abort, 'abort'))),
          ),
        (done) => this.checking.set(done),
      );
      this.lastCheck.set(
        await firstValueFrom(
          this.#http.post<NetworkCheck>(`${API_BASE}/training/network-check`, measured, BY_PERSON),
        ),
      );
    } catch (err) {
      this.checkError.set(whyNot(err, 'Check again when the network is back.'));
    } finally {
      this.checking.set(null);
    }
  }
}
