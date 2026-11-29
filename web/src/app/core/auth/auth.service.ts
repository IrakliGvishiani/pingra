import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, Subject, catchError, defer, finalize, firstValueFrom, map, shareReplay, throwError } from 'rxjs';
import { ApiError } from '../api/api-error';
import { SessionDto } from '../api/models';
import { CLOCK } from '../platform/tokens';
import { decodeClaims } from './jwt';
import { SessionApi } from './session-api';
import { SessionLock, SignOutChannel } from './tabs';

export type SessionStatus = 'signed-in' | 'signed-out' | 'unavailable';

/** Why a session that existed in this tab is over. */
export type SessionEnd = 'expired' | 'signed-out' | 'signed-out-elsewhere' | 'other-account';

const REFRESH_BEFORE_EXPIRY_MS = 30_000;

/**
 * The session of this tab. The access token lives here, in memory, and nowhere else. Navigation and messages at the
 * end of a session belong to SessionEndHandler.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly api = inject(SessionApi);
  private readonly lock = inject(SessionLock);
  private readonly channel = inject(SignOutChannel);
  private readonly clock = inject(CLOCK);

  private readonly token = signal<string | null>(null);
  private readonly endings = new Subject<SessionEnd>();
  private restoring: Promise<SessionStatus> | null = null;
  private inFlight: Observable<string> | null = null;
  private expiresAt = 0;
  private cancelRefresh: () => void = () => undefined;
  private generation = 0;

  readonly accessToken = this.token.asReadonly();
  readonly isAuthenticated = computed(() => this.token() !== null);
  readonly claims = computed(() => {
    const token = this.token();
    return token === null ? null : decodeClaims(token);
  });

  /** Emits once per session that ended. */
  readonly ended: Observable<SessionEnd> = this.endings.asObservable();

  constructor() {
    this.channel.onSignOut(() => this.end('signed-out-elsewhere'));
  }

  /** Changes with every login and every end. A result that started under another session must not be used. */
  get sessionId(): number {
    return this.generation;
  }

  /** True when the access token is certainly too old to be sent. */
  get needsRefresh(): boolean {
    return this.isAuthenticated() && this.clock.now().getTime() >= this.expiresAt;
  }

  /** Started once by the app initializer. */
  restore(): Promise<SessionStatus> {
    return (this.restoring ??= this.attemptRestore());
  }

  /** After 'unavailable': asks again. */
  retryRestore(): Promise<SessionStatus> {
    if (this.isAuthenticated()) {
      return Promise.resolve('signed-in');
    }

    this.restoring = this.attemptRestore();
    return this.restoring;
  }

  /** Every guard awaits this. Before the restore has settled, nobody knows whether the user is signed in. */
  async whenSessionReady(): Promise<SessionStatus> {
    const restored = await this.restore();
    if (this.isAuthenticated()) {
      return 'signed-in';
    }

    return restored === 'unavailable' ? 'unavailable' : 'signed-out';
  }

  login(email: string, password: string): Observable<void> {
    return this.api.login(email, password).pipe(
      map((session) => {
        this.generation++;
        this.inFlight = null;
        this.token.set(null);
        this.restoring = Promise.resolve('signed-in');
        this.store(session);
      }),
    );
  }

  /** One refresh at a time in this tab; every caller shares its result. */
  refresh(): Observable<string> {
    if (this.inFlight) {
      return this.inFlight;
    }

    const generation = this.generation;
    const flight: Observable<string> = defer(() => this.lock.run(() => this.requestRefresh(generation))).pipe(
      map((session) => this.acceptRefreshed(session, generation)),
      catchError((error: unknown) => {
        if (generation === this.generation && error instanceof ApiError && error.code === 'invalid_refresh_token') {
          this.end('expired');
        }
        return throwError(() => error);
      }),
      finalize(() => {
        if (this.inFlight === flight) {
          this.inFlight = null;
        }
      }),
      shareReplay({ bufferSize: 1, refCount: false }),
    );
    this.inFlight = flight;
    return flight;
  }

  /**
   * Fails when the server cannot be reached: the cookie would still be valid, so pretending to be signed out would be
   * a lie that the next reload uncovers.
   */
  async logout(): Promise<void> {
    await this.lock.run(() => firstValueFrom(this.api.logout(), { defaultValue: null }));
    this.channel.announce();
    this.end('signed-out');
  }

  async logoutEverywhere(): Promise<void> {
    await firstValueFrom(this.api.logoutAll(), { defaultValue: null });
    this.channel.announce();
    this.end('signed-out');
  }

  private async attemptRestore(): Promise<SessionStatus> {
    try {
      await firstValueFrom(this.refresh());
      return 'signed-in';
    } catch (error) {
      // Only a rejected refresh means "signed out". Everything else says nothing about the session.
      return error instanceof ApiError && error.code === 'invalid_refresh_token' ? 'signed-out' : 'unavailable';
    }
  }

  private requestRefresh(generation: number): Promise<SessionDto> {
    // While waiting for the lock the user may have signed out or in.
    this.ensureCurrent(generation);
    return firstValueFrom(this.api.refresh());
  }

  private acceptRefreshed(session: SessionDto, generation: number): string {
    this.ensureCurrent(generation);
    const before = this.claims()?.userId;
    const after = decodeClaims(session.accessToken)?.userId;
    if (before !== undefined && before !== after) {
      // Another tab signed in as somebody else. Everything on this page belongs to the previous user.
      this.end('other-account');
      throw new ApiError(401, 'unauthorized');
    }

    this.store(session);
    return session.accessToken;
  }

  private ensureCurrent(generation: number): void {
    if (generation !== this.generation) {
      throw new ApiError(401, 'unauthorized');
    }
  }

  private store(session: SessionDto): void {
    const claims = decodeClaims(session.accessToken);
    if (claims === null) {
      throw new ApiError(200, 'unexpected_response');
    }

    this.cancelRefresh();
    this.token.set(session.accessToken);
    this.expiresAt = this.clock.now().getTime() + claims.lifetimeMs;
    this.cancelRefresh = this.clock.schedule(
      // A failure is not reported: the next request refreshes again and reports it.
      () => this.refresh().subscribe({ error: () => undefined }),
      Math.max(claims.lifetimeMs - REFRESH_BEFORE_EXPIRY_MS, 1_000),
    );
  }

  private end(reason: SessionEnd): void {
    if (!this.isAuthenticated()) {
      return;
    }

    this.generation++;
    this.inFlight = null;
    this.cancelRefresh();
    this.restoring = Promise.resolve('signed-out');
    this.token.set(null);
    this.endings.next(reason);
  }
}
