import { Component, inject, input, signal } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { Router } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { safeReturnUrl } from '../../core/auth/return-url';

/** Shown when the API cannot be reached. The session is kept, and the user returns to the same page. */
@Component({
  imports: [MatButton],
  template: `
    <h1>Pingra cannot be reached</h1>
    <p role="alert">Check your connection and try again. You are not signed out.</p>
    <button matButton="filled" type="button" (click)="retry()" [disabled]="busy()">Try again</button>
    @if (failed()) {
      <p role="status">Still not reachable.</p>
    }
  `,
})
export class UnavailablePage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  readonly returnUrl = input<string>();

  protected readonly busy = signal(false);
  protected readonly failed = signal(false);

  protected async retry(): Promise<void> {
    this.busy.set(true);
    this.failed.set(false);
    if ((await this.auth.retryRestore()) === 'unavailable') {
      this.failed.set(true);
    } else {
      // The guards of that page decide again, and lead to the sign-in if the session is over.
      await this.router.navigateByUrl(safeReturnUrl(this.returnUrl()));
    }
    this.busy.set(false);
  }
}
