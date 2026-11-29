import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, inject, provideAppInitializer, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { routes } from './app.routes';
import { authInterceptor } from './core/auth/auth.interceptor';
import { AuthService } from './core/auth/auth.service';
import { LinkToken } from './core/auth/link-token';
import { SessionEndHandler } from './core/auth/session-end-handler';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideAppInitializer(() => {
      // First of all, so that a token never stays in the address bar while the session is restored.
      inject(LinkToken).capture();
      inject(SessionEndHandler).listen();
      // Not awaited: the page renders at once, and every guard waits for whenSessionReady().
      void inject(AuthService).restore();
    }),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withFetch(), withInterceptors([authInterceptor])),
  ],
};
