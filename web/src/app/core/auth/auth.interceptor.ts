import { HttpErrorResponse, HttpEvent, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Observable, catchError, of, switchMap, throwError } from 'rxjs';
import { API_BASE } from '../api/api-client';
import { AuthService } from './auth.service';

const AUTH_PREFIX = `${API_BASE}/auth/`;

/** Public status pages: anonymous by design, for visitors who are not signed in. */
export const PUBLIC_PREFIX = `${API_BASE}/public/`;

/** Auth endpoints that take the access token. The others are anonymous or use the cookie. */
const BEARER_AUTH_PATHS = [`${AUTH_PREFIX}me`, `${AUTH_PREFIX}change-password`, `${AUTH_PREFIX}logout-all`];

/**
 * Adds the access token to calls of our own API. A 401 is answered with one shared refresh and one retry. Auth
 * endpoints are never retried; an expired token is refreshed before they are called.
 */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  // Relative URLs of the API only: the token must never reach another origin.
  if (!request.url.startsWith(`${API_BASE}/`)) {
    return next(request);
  }

  // Never a token, never a refresh: a signed-in user sees exactly what everybody sees.
  if (request.url.startsWith(PUBLIC_PREFIX)) {
    return next(request);
  }

  const isAuthEndpoint = request.url.startsWith(AUTH_PREFIX);
  if (isAuthEndpoint && !BEARER_AUTH_PATHS.includes(request.url)) {
    return next(request);
  }

  const auth = inject(AuthService);
  const session = auth.sessionId;
  const send = (token: string | null): Observable<HttpEvent<unknown>> =>
    next(token === null ? request : request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }));

  const start: Observable<string | null> = auth.needsRefresh ? auth.refresh() : of(auth.accessToken());
  return start.pipe(
    switchMap((token) =>
      send(token).pipe(
        catchError((error: unknown) => {
          const unauthorized = error instanceof HttpErrorResponse && error.status === 401;
          const current = auth.accessToken();
          // After the end of the session there is nothing to retry, and a new session may belong to someone else.
          if (!unauthorized || isAuthEndpoint || current === null || session !== auth.sessionId) {
            return throwError(() => error);
          }

          // Another request may have refreshed while this one was on its way.
          return (current === token ? auth.refresh() : of(current)).pipe(switchMap(send));
        }),
      ),
    ),
  );
};
