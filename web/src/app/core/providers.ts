import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  type EnvironmentProviders,
  type Provider,
  type Signal,
  effect,
  inject,
  makeEnvironmentProviders,
  untracked,
  provideAppInitializer,
} from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from './api/api';
import { demoOn } from './demo/demo-mode';
import { SLOW_MS, justTapped } from './demo/demo.service';
import { BrowserSpeech, Speech } from './speech/speech';
import { LiveConnection } from './live/live-connection';
import { LockService, type OnlineResume } from './lock/lock.service';
import { rerouteAfterRefresh } from './session/roles';
import { SessionService } from './session/session.service';
import { LiveDb } from './store/live-db';
import { SnapshotStore } from './store/snapshot-store';
import { CommandService } from './sync/command.service';
import { HttpTransport } from './sync/http-transport';
import { SyncWorker } from './sync/sync-worker';

async function resumeOnline(
  http: HttpClient,
  session: SessionService,
  staffId: string,
  pin: string,
): Promise<OnlineResume> {
  try {
    await firstValueFrom(
      http.post(
        `${API_BASE}/session/resume`,
        { staffId, pin },
        { headers: { 'X-User-Activity': '1' } },
      ),
    );
    return 'ok';
  } catch (e) {
    // A removed device says nothing about the PIN; the app asks for a device code instead of the lock screen.
    if (session.noteRefusal(e)) return 'no_shift';
    // Only 401 is a wrong PIN and 423 a blocked one; anything else (400, 403 csrf, 429, 5xx, no response) is no
    // answer about the PIN, so the local check decides and the server's refusal never counts as a failure.
    if (e instanceof HttpErrorResponse && e.status === 401)
      return (e.error as { code?: string } | null)?.code === 'no_shift' ? 'no_shift' : 'wrong';
    if (e instanceof HttpErrorResponse && e.status === 423) return 'blocked';
    return 'offline';
  }
}

/** After a 401/403 the queue waits; a fresh sign-in sends the same commands again (ADR 0015 B6). Needs an injection context. */
export function resumeSyncOnSignIn(
  session: Signal<{ staffId?: string } | null>,
  worker: SyncWorker,
): void {
  effect(() => {
    if (session()?.staffId && untracked(worker.needsAuth)) void worker.resumeAfterAuth();
  });
}

const services: Provider[] = [
  { provide: LiveDb, useFactory: () => new LiveDb() },
  { provide: SnapshotStore, useFactory: () => new SnapshotStore() },
  { provide: SyncWorker, useFactory: () => new SyncWorker(inject(LiveDb), inject(HttpTransport)) },
  {
    provide: CommandService,
    useFactory: () => {
      const session = inject(SessionService);
      const worker = inject(SyncWorker);
      return new CommandService(
        inject(LiveDb),
        inject(SnapshotStore),
        session.staffId,
        () => void worker.drain(),
      );
    },
  },
  {
    provide: LockService,
    useFactory: () => {
      const http = inject(HttpClient);
      const session = inject(SessionService);
      return new LockService(
        inject(LiveDb),
        (staffId, pin) => resumeOnline(http, session, staffId, pin),
        demoOn(),
      );
    },
  },
  { provide: Speech, useFactory: () => new BrowserSpeech() },
  { provide: LiveConnection, useFactory: () => new LiveConnection() },
];

/** The device core: stores, outbox and sync, session, lock and the live connection. */
export function provideCore(): EnvironmentProviders {
  return makeEnvironmentProviders([
    services,
    provideAppInitializer(async () => {
      const session = inject(SessionService);
      const worker = inject(SyncWorker);
      const lock = inject(LockService);
      const router = inject(Router);
      // inject() and effect() work only before the first await (injection context).
      resumeSyncOnSignIn(session.session, worker);
      // Render from the cached session at once; the server check runs in the background (ADR 0004 cold start).
      await session.restore();
      // A device that was locked before a reload opens locked (ADR 0009).
      await lock.restore();
      if (demoOn()) {
        // Which screen opens depends on the server's word, not on an old copy: a visitor whose session is over, or whose
        // server still sleeps, starts at the start screen. Without a network the copy stays (the app works offline).
        // A tap has just named this session, so its screen opens however slow the server is.
        const tapped = justTapped();
        const answered = await Promise.race([
          session.refresh(),
          new Promise<false>((done) => setTimeout(() => done(false), SLOW_MS)),
        ]);
        if (!answered && !tapped && navigator.onLine) session.session.set(null);
        worker.start();
        return;
      }
      const cached = session.staffId();
      void session.refresh().then(() => {
        const target = rerouteAfterRefresh(router.url, cached, session.session());
        if (target) void router.navigateByUrl(target);
      });
      worker.start();
    }),
  ]);
}
