import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { ApiError } from '../api/api-error';
import { errorMessage } from '../api/error-messages';
import { AuthService } from '../auth/auth.service';
import { ToastService } from '../ui/toast.service';
import { CurrentOrganization } from './current-organization';
import { OrganizationsStore } from './organizations.store';

/** What a failed action inside an organization means for the page: changed role, gone organization, or just a message. */
@Injectable({ providedIn: 'root' })
export class OrganizationErrors {
  private readonly auth = inject(AuthService);
  private readonly current = inject(CurrentOrganization);
  private readonly store = inject(OrganizationsStore);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);

  async handle(cause: unknown): Promise<void> {
    const error = ApiError.from(cause);
    if (!this.auth.isAuthenticated()) {
      return; // The end of the session has its own message.
    }

    if (error.status === 403) {
      this.toast.show(errorMessage(error));
      // The server is authoritative: show what the role really is.
      await this.current.reload().catch((reason: unknown) => this.leaveIfGone(reason));
      return;
    }

    if (!(await this.leaveIfGone(error))) {
      this.toast.show(errorMessage(error));
    }
  }

  private async leaveIfGone(cause: unknown): Promise<boolean> {
    const error = ApiError.from(cause);
    if (error.status !== 404 || error.code !== 'not_found') {
      return false;
    }

    this.current.clear();
    await this.store.refresh().catch(() => undefined);
    await this.router.navigate(['/organizations/gone']);
    return true;
  }
}
