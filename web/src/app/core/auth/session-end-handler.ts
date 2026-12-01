import { Injectable, inject } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { Router } from '@angular/router';
import { ToastService } from '../ui/toast.service';
import { AuthService, SessionEnd } from './auth.service';

const MESSAGES: Readonly<Record<SessionEnd, string>> = {
  expired: 'Your session has ended. Please sign in again.',
  'signed-out': 'You are signed out.',
  'signed-out-elsewhere': 'You signed out in another tab.',
  'other-account': 'A different account was signed in in another tab.',
};

/** What the user notices when a session ends: one message and one navigation. */
@Injectable({ providedIn: 'root' })
export class SessionEndHandler {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  private readonly dialogs = inject(MatDialog);

  /** Called once at startup. */
  listen(): void {
    this.auth.ended.subscribe((reason) => this.handle(reason));
  }

  private handle(reason: SessionEnd): void {
    this.dialogs.closeAll();
    this.toast.show(MESSAGES[reason]);
    // After a deliberate sign-out the next person should not land on the page of the previous one.
    const returnUrl = reason === 'expired' ? this.router.url : null;
    // Nobody waits for it, and nobody could do anything about a failure (a route that does not load). It is deliberately not
    // caught: the global error listener of the application reports it, and in tests it fails the run.
    void this.router.navigate(['/auth/login'], { queryParams: returnUrl ? { returnUrl } : {} });
  }
}
