import { Component, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatButton } from '@angular/material/button';
import { defer, map, of, throwError } from 'rxjs';
import { AccountApi } from '../../core/api/account-api';
import { ApiError } from '../../core/api/api-error';
import { LinkToken } from '../../core/auth/link-token';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';

@Component({
  imports: [RouterLink, MatButton, StatePanel],
  template: `
    <h1>Confirm your email</h1>
    <app-state-panel [loading]="confirmation.loading()" [error]="confirmation.error()" (retry)="confirm()">
      <p role="status">Your email address is confirmed. You can sign in now.</p>
      <a matButton="filled" routerLink="/auth/login">Sign in</a>
    </app-state-panel>
    @if (confirmation.error()) {
      <p class="links"><a routerLink="/auth/login">Sign in to request a new link</a></p>
    }
  `,
})
export class ConfirmEmailPage {
  private readonly accounts = inject(AccountApi);
  private readonly link = inject(LinkToken);
  private token: string | null = null;

  protected readonly confirmation = new Loadable<boolean>();

  constructor() {
    // Emits again when another link is opened in this tab while the page is open.
    inject(ActivatedRoute)
      .fragment.pipe(takeUntilDestroyed())
      .subscribe(() => {
        this.link.capture();
        const token = this.link.take();
        if (token !== null || this.token === null) {
          this.token = token;
          this.confirm();
        }
      });
  }

  protected confirm(): void {
    void this.confirmation.load(
      defer(() =>
        this.token === null
          ? throwError(() => new ApiError(400, 'invalid_token'))
          : this.accounts.confirmEmail(this.token),
      ).pipe(map(() => true)),
    );
  }
}
