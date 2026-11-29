import { Injectable, inject } from '@angular/core';
import { BROADCAST_CHANNEL, WEB_LOCKS } from '../platform/tokens';

/** Runs cookie operations one after the other across all tabs, because the tabs share one refresh cookie. */
@Injectable({ providedIn: 'root' })
export class SessionLock {
  private readonly locks = inject(WEB_LOCKS);

  run<T>(action: () => Promise<T>): Promise<T> {
    // Without Web Locks the single flight per tab and the grace window of the API remain.
    return this.locks ? this.locks.request('pingra-session', action) : action();
  }
}

/** Tells the other tabs that the user signed out here. */
@Injectable({ providedIn: 'root' })
export class SignOutChannel {
  private static readonly message = 'signed-out';

  private readonly channel = inject(BROADCAST_CHANNEL)('pingra-session');

  announce(): void {
    this.channel?.post(SignOutChannel.message);
  }

  onSignOut(listener: () => void): void {
    this.channel?.listen((message) => {
      if (message === SignOutChannel.message) {
        listener();
      }
    });
  }
}
