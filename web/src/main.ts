import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { App } from './app/app';

bootstrapApplication(App, appConfig)
  // eslint-disable-next-line no-console -- a bootstrap failure carries no patient data
  .catch((err) => console.error(err));
