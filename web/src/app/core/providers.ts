import {
  type EnvironmentProviders,
  inject,
  makeEnvironmentProviders,
  provideAppInitializer,
} from '@angular/core';
import { LiveConnection } from './live/live-connection';
import { SessionService } from './session/session.service';

/** The device core: session and the live connection. */
export function provideCore(): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: LiveConnection, useFactory: () => new LiveConnection() },
    provideAppInitializer(() => {
      // Render at once; the server check runs in the background (ADR 0004 cold start).
      void inject(SessionService).refresh();
    }),
  ]);
}
