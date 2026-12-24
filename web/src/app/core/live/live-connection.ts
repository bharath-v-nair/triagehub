import { signal } from '@angular/core';
import {
  DefaultHttpClient,
  HubConnectionBuilder,
  HubConnectionState,
  NullLogger,
  type HubConnection,
} from '@microsoft/signalr';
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

  /**
   * Until when this device knew what the server knew (ADR 0037): null while it is in contact, the last contact after that, and
   * the start of time when there never was one, so a triage by someone else is not taken as seen.
   */
  dataAsOf(): string | null {
    return this.state() === 'offline' || !this.online()
      ? new Date(this.lastDataAt() ?? 0).toISOString()
      : null;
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
