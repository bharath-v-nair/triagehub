import {
  provideHttpClient,
  withFetch,
  withInterceptors,
  withXsrfConfiguration,
} from '@angular/common/http';
import {
  type ApplicationConfig,
  isDevMode,
  provideBrowserGlobalErrorListeners,
} from '@angular/core';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { provideServiceWorker } from '@angular/service-worker';
import { routes } from './app.routes';
import { contactInterceptor } from './core/live/live-connection';
import { deviceReportInterceptor } from './core/platform/device-report';
import { demoSessionInterceptor } from './core/demo/demo.service';
import { provideCore } from './core/providers';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(
      withFetch(),
      withXsrfConfiguration({ cookieName: '__Host-th_xsrf', headerName: 'X-XSRF-TOKEN' }),
      withInterceptors([deviceReportInterceptor, contactInterceptor, demoSessionInterceptor]),
    ),
    provideCore(),
    provideServiceWorker('ngsw-worker.js', {
      enabled: !isDevMode(),
      registrationStrategy: 'registerWhenStable:30000',
    }),
  ],
};
