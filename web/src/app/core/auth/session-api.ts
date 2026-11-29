import { Injectable, inject } from '@angular/core';
import { Observable, race } from 'rxjs';
import { API_CLIENT } from '../api/api-client';
import { ApiError } from '../api/api-error';
import { SessionDto } from '../api/models';
import { CLOCK } from '../platform/tokens';

/** Marks requests that are authenticated by the cookie alone (CSRF defense, ADR 0008). */
const CLIENT_HEADER = { 'X-Pingra-Client': 'web' };

/** A hanging refresh would hold the cross-tab lock and block every other tab. */
export const REFRESH_TIMEOUT_MS = 15_000;

@Injectable({ providedIn: 'root' })
export class SessionApi {
  private readonly api = inject(API_CLIENT);
  private readonly clock = inject(CLOCK);

  login(email: string, password: string): Observable<SessionDto> {
    return this.api.post('/auth/login', { email, password });
  }

  refresh(): Observable<SessionDto> {
    const deadline = new Observable<never>((subscriber) =>
      this.clock.schedule(() => subscriber.error(new ApiError(0, 'network_error')), REFRESH_TIMEOUT_MS),
    );
    return race(this.api.post<SessionDto>('/auth/refresh', {}, { headers: CLIENT_HEADER }), deadline);
  }

  logout(): Observable<unknown> {
    return this.api.post('/auth/logout', {}, { headers: CLIENT_HEADER });
  }

  logoutAll(): Observable<unknown> {
    return this.api.post('/auth/logout-all', {});
  }
}
