import { DatePipe, NgTemplateOutlet } from '@angular/common';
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
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import {
  CENTRAL_ROLES,
  type Device,
  HOSPITAL_ROLES,
  KINDS,
  type Person,
  type Role,
  type Setup,
  type Site,
  deviceOrder,
  goodUserName,
  isScreen,
  roleName,
  toggled,
  trouble,
} from './setup-view';

type Tab = 'people' | 'devices' | 'hospitals';

/**
 * S18 setup (ADR 0036): people, devices and hospitals, for the central admin; people and devices of the own hospital for a
 * hospital admin (ADR 0049). A password, a device code and an authenticator
 * key are shown once and kept only until the admin closes them.
 */
@Component({
  selector: 'th-setup-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, DatePipe, NgTemplateOutlet],
  templateUrl: './setup-screen.html',
  styleUrl: './setup-screen.css',
})
export class SetupScreen {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  readonly #session = inject(SessionService);
  protected readonly central = computed(() => !!this.#session.session()?.central);
  protected readonly tabs = computed((): { id: Tab; label: string }[] => [
    { id: 'people', label: 'People' },
    { id: 'devices', label: 'Devices' },
    ...(this.central() ? [{ id: 'hospitals' as const, label: 'Hospitals' }] : []),
  ]);
  protected readonly hospitalRoles = computed(() =>
    HOSPITAL_ROLES.filter((r) => this.central() || r.role !== 'Admin'),
  );
  protected readonly centralRoles = CENTRAL_ROLES;
  protected readonly kinds = Object.entries(KINDS) as [Device['kind'], string][];
  protected readonly kindName = KINDS;
  protected readonly isScreen = isScreen;
  protected readonly roleName = roleName;
  protected readonly trouble = trouble;

  protected readonly tab = signal<Tab>('people');
  protected readonly data = signal<Setup | null>(null);
  protected readonly sites = signal<Site[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; tone: 'info' | 'warning' } | null>(null);
  /** A secret to hand over, on show until the admin closes it. */
  protected readonly secret = signal<{ title: string; value: string; hint: string } | null>(null);

  protected readonly query = signal('');
  /** '' = everywhere, 'central' = no hospital, else a site id. */
  protected readonly place = signal('');
  readonly #here = (siteId: string | null) =>
    !this.place() || (this.place() === 'central' ? !siteId : siteId === this.place());
  protected readonly people = computed(() => {
    const q = this.query().trim().toLowerCase();
    return (this.data()?.staff ?? []).filter(
      (p) => this.#here(p.siteId) && `${p.displayName} ${p.userName}`.toLowerCase().includes(q),
    );
  });
  protected readonly devices = computed(() => {
    const q = this.query().trim().toLowerCase();
    return deviceOrder(this.data()?.devices ?? []).filter(
      (d) => this.#here(d.siteId) && `${d.label} ${KINDS[d.kind]}`.toLowerCase().includes(q),
    );
  });

  /** What is open: 'new', or the id of the row under change. One form at a time. */
  protected readonly open = signal<string | null>(null);
  /** The action that waits for a second press. */
  protected readonly sure = signal<'password' | 'key' | 'block' | 'revoke' | null>(null);
  protected readonly name = signal('');
  protected readonly userName = signal('');
  protected readonly where = signal('');
  protected readonly roles = signal<Role[]>([]);
  protected readonly kind = signal<Device['kind']>('tablet');
  protected readonly code = signal('');
  protected readonly district = signal('');

  protected readonly missing = computed(() => {
    const open = this.open();
    if (!open) return null;
    switch (this.tab()) {
      case 'people':
        if (open === 'new' && this.name().trim().length < 2) return 'Write the name.';
        if (open === 'new' && !goodUserName(this.userName()))
          return 'A user name has 3 or more small letters, digits, dots or dashes.';
        if (!this.where()) return 'Choose the hospital, or “All hospitals” for the study team.';
        return this.roles().length ? null : 'Choose one role or more.';
      case 'devices':
        if (!this.where()) return 'Choose the hospital.';
        if (!this.name().trim()) return 'Give the device a name, for example “Triage tablet 2”.';
        return isScreen(this.kind()) && !/^\d{6}$/.test(this.code())
          ? 'Type the 6 digits that the screen shows.'
          : null;
      case 'hospitals':
        return this.name().trim().length < 2 ? 'Write the name.' : null;
    }
  });

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    try {
      const [data, sites] = await Promise.all([
        firstValueFrom(this.#http.get<Setup>(`${API_BASE}/admin/setup`)),
        firstValueFrom(this.#http.get<Site[]>(`${API_BASE}/admin/sites`)),
      ]);
      this.data.set(data);
      this.sites.set(sites);
    } catch (e) {
      this.error.set(failure(e));
    }
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected siteCode(id: string | null): string {
    return id ? (this.sites().find((s) => s.id === id)?.code ?? '?') : 'All hospitals';
  }

  protected peopleAt(siteId: string): number {
    return this.data()!.staff.filter((p) => p.siteId === siteId && p.isActive).length;
  }

  protected devicesAt(siteId: string): number {
    return this.data()!.devices.filter((d) => d.siteId === siteId && !d.revokedAt).length;
  }

  protected show(tab: Tab): void {
    if (this.#secretFirst()) return;
    this.message.set(null);
    this.tab.set(tab);
    this.query.set('');
    if (tab === 'devices' && this.place() === 'central') this.place.set('');
    this.close();
  }

  protected add(): void {
    this.#start('new', { where: this.central() ? this.place() : this.sites()[0].id });
  }

  protected edit(row: Person | Site): void {
    if ('userName' in row)
      // Only roles this form offers: one it cannot show could not be taken away either.
      this.#start(row.id, {
        where: row.siteId ?? 'central',
        roles: (row.siteId ? HOSPITAL_ROLES : CENTRAL_ROLES)
          .map((r) => r.role)
          .filter((r) => row.roles.includes(r)),
      });
    else this.#start(row.id, { name: row.name, district: row.district ?? '' });
  }

  protected close(): void {
    const id = this.open();
    this.open.set(null);
    this.sure.set(null);
    if (id) this.#focus(`[data-open="${id}"]`);
  }

  protected setWhere(where: string): void {
    // Hospital and central roles never mix, so a switch between them starts again.
    if ((where === 'central') !== (this.where() === 'central')) this.roles.set([]);
    this.where.set(where);
  }

  protected toggle(role: Role): void {
    const siteId = this.where() === 'central' ? null : this.where();
    this.roles.update((r) => toggled(r, role, siteId));
  }

  protected async save(e: Event): Promise<void> {
    e.preventDefault();
    const id = this.open();
    if (!id || this.missing()) return;
    const siteId = this.where() === 'central' ? null : this.where();
    if (this.tab() === 'hospitals') {
      const body = { name: this.name().trim(), district: this.district().trim() || null };
      await this.#send('PUT', `/admin/sites/${id}`, body, 'Hospital saved.');
    } else if (this.tab() === 'devices') await this.#addDevice(siteId!);
    else if (id === 'new') {
      const body = {
        userName: this.userName(),
        displayName: this.name().trim(),
        roles: this.roles(),
        siteId,
      };
      const made = await this.#send<{ password: string }>('POST', '/admin/staff', body, null);
      if (made)
        this.#secret(
          `Password of ${body.displayName}`,
          made.password,
          siteId
            ? `User name: ${body.userName}. Hand both over in person.`
            : `User name: ${body.userName}. The study team also needs an authenticator key: open this person to make one.`,
        );
    } else
      await this.#send(
        'PUT',
        `/admin/staff/${id}/roles`,
        { roles: this.roles(), siteId },
        'Access changed. Open shifts of this person have ended.',
      );
  }

  async #addDevice(siteId: string): Promise<void> {
    const [kind, label] = [this.kind(), this.name().trim()];
    if (isScreen(kind)) {
      const body = { code: this.code(), siteId, kind, label };
      await this.#send('POST', '/admin/display-pairings', body, 'Paired. The screen starts now.');
      return;
    }
    const made = await this.#send<{ code: string }>(
      'POST',
      '/admin/enrolment-codes',
      { siteId, kind, label },
      null,
    );
    if (made)
      this.#secret(
        `Code for ${label}`,
        made.code,
        'Open TriageHub on the device and type this code. It works once and only for a short time.',
      );
  }

  /** First press asks, second press does it. */
  protected async act(what: 'password' | 'key' | 'block', p: Person): Promise<void> {
    if (this.sure() !== what) return this.sure.set(what);
    if (what === 'block')
      await this.#send(
        'PUT',
        `/admin/staff/${p.id}/active`,
        { active: !p.isActive },
        p.isActive
          ? `${p.displayName} is blocked and signed out.`
          : `${p.displayName} can sign in.`,
      );
    else if (what === 'password') {
      const made = await this.#send<{ password: string }>(
        'POST',
        `/admin/staff/${p.id}/password`,
        {},
        null,
      );
      if (made)
        this.#secret(
          `New password of ${p.displayName}`,
          made.password,
          `User name: ${p.userName}. The old password no longer works.`,
        );
    } else {
      const made = await this.#send<{ secret: string }>(
        'POST',
        `/admin/staff/${p.id}/totp`,
        {},
        null,
      );
      if (made)
        this.#secret(
          `Authenticator key of ${p.displayName}`,
          made.secret,
          'Type it in the authenticator app as a time-based key. An older key no longer works.',
        );
    }
  }

  protected async revoke(d: Device): Promise<void> {
    if (this.open() !== d.id || this.sure() !== 'revoke') {
      this.open.set(d.id);
      this.sure.set('revoke');
      this.#focus('[data-keep]');
      return;
    }
    await this.#send(
      'POST',
      `/admin/devices/${d.id}/revoke`,
      {},
      `${d.label} is revoked. It must be enrolled again to work.`,
    );
  }

  protected closeSecret(): void {
    this.secret.set(null);
    this.#focus('[data-open="new"]');
  }

  #secret(title: string, value: string, hint: string): void {
    this.secret.set({ title, value, hint });
    this.#focus('#su-secret');
  }

  /** A password must not stand above another person's form: close it first. */
  #secretFirst(): boolean {
    if (this.secret()) this.#focus('#su-secret');
    return !!this.secret();
  }

  #start(
    id: string,
    o: { name?: string; where?: string; roles?: Role[]; district?: string } = {},
  ): void {
    if (this.#secretFirst()) return;
    this.message.set(null);
    this.sure.set(null);
    this.open.set(id);
    this.name.set(o.name ?? '');
    this.userName.set('');
    this.where.set(o.where ?? '');
    this.roles.set(o.roles ?? []);
    this.kind.set('tablet');
    this.code.set('');
    this.district.set(o.district ?? '');
    this.#focus('#su-form-title');
  }

  async #send<T = object>(
    method: string,
    path: string,
    body: object,
    done: string | null,
  ): Promise<T | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    this.message.set(null);
    try {
      const answer = await firstValueFrom(
        this.#http.request<T>(method, `${API_BASE}${path}`, { body }),
      );
      this.close();
      if (done) this.message.set({ text: done, tone: 'info' });
      this.#focus('#su-message');
      void this.load(); // not awaited: a one-time password must not wait for the lists
      return answer ?? ({} as T);
    } catch (e) {
      this.message.set({ text: failure(e), tone: 'warning' });
      this.#focus('#su-message');
      return null;
    } finally {
      this.busy.set(false);
    }
  }

  #focus(selector: string): void {
    afterNextRender(() => this.#host.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this.#injector,
    });
  }
}

/** A refusal carries the server's own sentence. */
function failure(e: unknown): string {
  const { status, error } = e instanceof HttpErrorResponse ? e : { status: 0, error: null };
  if (status === 401 || error?.code === 'csrf') return 'Sign in again to use setup.';
  return status >= 400 && status < 500 && typeof error?.title === 'string'
    ? `${error.title}.`
    : 'The server did not answer. Check the connection and try again.';
}
