import { HttpResponse, type HttpInterceptorFn } from '@angular/common/http';
import { inject, signal } from '@angular/core';
import {
  DefaultHttpClient,
  HubConnectionBuilder,
  HubConnectionState,
  NullLogger,
  type HubConnection,
} from '@microsoft/signalr';
import { tap } from 'rxjs';
import { API_BASE } from '../api/api';
import { XsrfHttpClient } from './xsrf-http-client';

/** Live / Connecting / Offline / Updates every 10 s (LLD §3 status chip, ADR 0010). */
export type LiveState = 'connecting' | 'live' | 'offline' | 'polling';

/**
 * The SignalR hub at /api/v1/hubs/live (ADR 0015 S25). The server picks the groups from the session. Missed changes are
 * caught up from GET /changes by version (the screens' job); when the hub cannot connect while the network is up
 * (WebSockets blocked), screens poll the feed every 10 s.
 */
export class LiveConnection {
  readonly state = signal<LiveState>('connecting');
  /** Last time data arrived from the server, for "data from 3 min ago". */
  readonly lastDataAt = signal<number | null>(null);
  #hub: HubConnection | undefined;
  readonly #listeners = new Set<(name: string, payload: unknown) => void>();

  constructor(
    private readonly online: () => boolean = () => globalThis.navigator?.onLine ?? true,
  ) {}

  async start(onChange: (name: string, payload: unknown) => void): Promise<void> {
    const hub = new HubConnectionBuilder()
      .withUrl(`${API_BASE}/hubs/live`, {
        httpClient: new XsrfHttpClient(new DefaultHttpClient(NullLogger.instance)),
      })
      .withAutomaticReconnect([0, 2_000, 5_000, 15_000])
      .build();
    this.#hub = hub;
    for (const name of ['change', 'displayChanged', 'wallChanged']) {
      hub.on(name, (payload: unknown) => {
        this.lastDataAt.set(Date.now());
        onChange(name, payload);
        this.#listeners.forEach((l) => l(name, payload));
      });
    }
    hub.onreconnecting(() => this.state.set(this.online() ? 'connecting' : 'offline'));
    hub.onreconnected(() => this.state.set('live'));
    hub.onclose(() => this.state.set(this.online() ? 'polling' : 'offline'));
    this.state.set('connecting');
    try {
      await hub.start();
      this.state.set('live');
      this.lastDataAt.set(Date.now());
    } catch {
      if (hub.state === HubConnectionState.Disconnected)
        this.state.set(this.online() ? 'polling' : 'offline');
    }
  }

  /** The board's data arrived by a plain request, for example while the hub is down. */
  contact(at = Date.now()): void {
    this.lastDataAt.set(Math.max(at, this.lastDataAt() ?? 0));
  }

  /**
   * Until when this device knew what the server knew (ADR 0037): null only while the hub is connected. WiFi without a server
   * behind it still looks "online", so everything else gives the last contact, or the start of time when there was none.
   */
  dataAsOf(): string | null {
    return this.state() === 'live' && this.online()
      ? null
      : new Date(this.lastDataAt() ?? 0).toISOString();
  }

  /** A screen's handler for hub pushes ("change", "displayChanged", "wallChanged"); returns the unsubscribe. */
  listen(listener: (name: string, payload: unknown) => void): () => void {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  async stop(): Promise<void> {
    await this.#hub?.stop();
  }
}

/** Answers that carry the zones of other people's triages: only these prove that this device knows them. */
const BOARD_DATA = new RegExp(`^${API_BASE}/(board|changes)\\b`);

export const contactInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.method !== 'GET' || !BOARD_DATA.test(req.url)) return next(req);
  const [live, asked] = [inject(LiveConnection), Date.now()];
  return next(req).pipe(
    tap((e) => {
      // What reached the server after the question may not be in the answer.
      if (e instanceof HttpResponse) live.contact(asked);
    }),
  );
};
