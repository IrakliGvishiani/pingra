import { Injectable, inject, signal } from '@angular/core';
import { SESSION_STORAGE } from '../platform/tokens';

const KEY = 'pingra.pending-invitation';

/**
 * Keeps the invitation token while the invitee signs in or registers. This is the only token that is ever stored, only
 * for this tab, and it is removed as soon as it was used or turned down.
 */
@Injectable({ providedIn: 'root' })
export class PendingInvitation {
  private readonly storage = inject(SESSION_STORAGE);
  private readonly current = signal<string | null>(this.storage.getItem(KEY));

  readonly token = this.current.asReadonly();

  keep(token: string): void {
    this.storage.setItem(KEY, token);
    this.current.set(token);
  }

  clear(): void {
    this.storage.removeItem(KEY);
    this.current.set(null);
  }
}
