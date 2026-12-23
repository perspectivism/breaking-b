import { bootstrapApplication } from '@angular/platform-browser';
import { App } from './app/app';
import { appConfig } from './app/app.config';
import { rest } from './app/core/rest';

// The first screen's code comes while sign-in is checked, not after it (DSN-04); the router then finds it loaded.
if (location.pathname === '/') {
  void import('./app/worksheet/worksheet-page');
}

rest()
  .then(() => bootstrapApplication(App, appConfig))
  .catch((error: unknown) => {
    console.error(error);
  });
