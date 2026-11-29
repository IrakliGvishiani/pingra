import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButton } from '@angular/material/button';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom, throwError } from 'rxjs';
import { ApiError } from '../../core/api/api-error';
import { errorMessage } from '../../core/api/error-messages';
import { InvitationPreviewDto } from '../../core/api/models';
import { OrganizationApi } from '../../core/api/organization-api';
import { AuthService } from '../../core/auth/auth.service';
import { LinkToken } from '../../core/auth/link-token';
import { PendingInvitation } from '../../core/invitations/pending-invitation';
import { OrganizationsStore } from '../../core/organizations/organizations.store';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';

const CLOSED: Readonly<Record<string, string>> = {
  Expired: 'invitation_expired',
  Revoked: 'invitation_revoked',
  Accepted: 'invitation_already_accepted',
};

@Component({
  imports: [MatButton, RouterLink, StatePanel],
  template: `
    <h1>Invitation</h1>
    <app-state-panel [loading]="preview.loading() || !sessionReady()" [error]="preview.error()" (retry)="load()">
      @if (preview.value(); as invitation) {
        <p data-testid="invitation">
          You were invited to <strong>{{ invitation.organizationName }}</strong> as
          <strong>{{ invitation.role }}</strong> (for {{ invitation.email }}).
        </p>
        @if (closed(); as message) {
          <p role="alert">{{ message }}</p>
          <a matButton="outlined" routerLink="/" (click)="pending.clear()">Continue to Pingra</a>
        } @else if (signedInAs(); as email) {
          <p>You are signed in as {{ email }}.</p>
          @if (failure(); as message) {
            <p role="alert">{{ message }}</p>
          }
          <div class="actions">
            <button matButton="filled" type="button" (click)="accept()" [disabled]="accepting()">Accept invitation</button>
            <button matButton type="button" (click)="decline()">Not now</button>
            @if (failure()) {
              <button matButton type="button" (click)="switchAccount()">Use another account</button>
            }
          </div>
        } @else {
          <p>Sign in or create an account with the invited address to accept.</p>
          <div class="actions">
            <a matButton="filled" routerLink="/auth/login">Sign in</a>
            <a matButton="outlined" routerLink="/auth/register">Create account</a>
          </div>
        }
      }
    </app-state-panel>
  `,
})
export class AcceptPage {
  private readonly api = inject(OrganizationApi);
  private readonly auth = inject(AuthService);
  private readonly link = inject(LinkToken);
  private readonly organizations = inject(OrganizationsStore);
  private readonly router = inject(Router);
  protected readonly pending = inject(PendingInvitation);

  protected readonly preview = new Loadable<InvitationPreviewDto>();
  protected readonly sessionReady = signal(false);
  protected readonly accepting = signal(false);
  protected readonly failure = signal<string | null>(null);

  protected readonly signedInAs = computed(() => this.auth.claims()?.email ?? null);
  protected readonly closed = computed(() => {
    const code = CLOSED[this.preview.value()?.status ?? ''];
    return code ? errorMessage(new ApiError(409, code)) : null;
  });

  constructor() {
    void this.auth.whenSessionReady().then(() => this.sessionReady.set(true));
    inject(ActivatedRoute)
      .fragment.pipe(takeUntilDestroyed())
      .subscribe(() => {
        this.link.capture();
        const token = this.link.take();
        if (token !== null) {
          this.pending.keep(token);
        }
        this.load();
      });
  }

  protected load(): void {
    const token = this.pending.token();
    this.failure.set(null);
    void this.preview
      .load(token ? this.api.previewInvitation(token) : throwError(() => new ApiError(404, 'invitation_not_found')))
      .then((error) => {
        // A token that leads nowhere must not bring the user back here after every sign-in.
        if (error?.code === 'invitation_not_found') {
          this.pending.clear();
        }
      });
  }

  protected async accept(): Promise<void> {
    const token = this.pending.token();
    if (!token || this.accepting()) {
      return;
    }

    this.accepting.set(true);
    this.failure.set(null);
    try {
      const organization = await firstValueFrom(this.api.acceptInvitation(token));
      this.pending.clear();
      await this.organizations.refresh().catch(() => undefined);
      await this.router.navigate(['/o', organization.slug]);
    } catch (cause) {
      const error = ApiError.from(cause);
      this.failure.set(errorMessage(error));
      if (error.status === 409) {
        this.load();
      }
    } finally {
      this.accepting.set(false);
    }
  }

  protected async decline(): Promise<void> {
    this.pending.clear();
    await this.router.navigateByUrl('/');
  }

  protected async switchAccount(): Promise<void> {
    // The token stays, so the invitation continues after the next sign-in.
    await this.auth.logout().catch((cause: unknown) => this.failure.set(errorMessage(ApiError.from(cause))));
  }
}
