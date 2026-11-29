import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, tap } from 'rxjs';
import { AccountApi } from '../api/account-api';
import { ProfileDto } from '../api/models';
import { AuthService } from './auth.service';

/** The profile of the signed-in user. Loaded after the session is ready and never needed by a guard. */
@Injectable({ providedIn: 'root' })
export class ProfileStore {
  private readonly api = inject(AccountApi);
  private readonly auth = inject(AuthService);
  private readonly loaded = signal<ProfileDto | null>(null);

  readonly profile = this.loaded.asReadonly();
  /** Something to show before the profile arrived. */
  readonly name = computed(() => this.loaded()?.displayName ?? this.auth.claims()?.email ?? '');

  constructor() {
    this.auth.ended.subscribe(() => this.loaded.set(null));
  }

  load(): Observable<ProfileDto> {
    return this.keep(this.api.profile());
  }

  rename(displayName: string): Observable<ProfileDto> {
    return this.keep(this.api.updateProfile(displayName));
  }

  private keep(request: Observable<ProfileDto>): Observable<ProfileDto> {
    const session = this.auth.sessionId;
    return request.pipe(
      tap((profile) => {
        if (session === this.auth.sessionId) {
          this.loaded.set(profile);
        }
      }),
    );
  }
}
