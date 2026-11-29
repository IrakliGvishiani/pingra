import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { firstValueFrom } from 'rxjs';
import { InvitationDto } from '../../core/api/models';
import { OrganizationApi } from '../../core/api/organization-api';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { ToastService } from '../../core/ui/toast.service';
import { InviteForm } from './invite-form';

@Component({
  imports: [DatePipe, MatButton, StatePanel, InviteForm],
  template: `
    <h1>Invitations</h1>
    @if (!allowed()) {
      <p role="status">Only Owners and Admins can see and manage invitations.</p>
    } @else {
      @if (organizationId(); as id) {
        <app-invite-form
          [organizationId]="id"
          [role]="current.role()"
          (invited)="invited($event)"
          (refused)="errors.handle($event)"
        />
      }
      <app-state-panel
        [loading]="invitations.loading()"
        [error]="invitations.error()"
        [empty]="invitations.value()?.length === 0"
        emptyText="There are no open invitations."
        (retry)="load()"
      >
        <ul class="rows">
          @for (invitation of invitations.value(); track invitation.id) {
            <li>
              <div class="main">
                <strong>{{ invitation.email }}</strong>
                <div class="sub">
                  {{ invitation.status === 'Expired' ? 'Expired' : 'Valid until' }}
                  {{ invitation.expiresAt | date: 'medium' }}
                </div>
              </div>
              <span class="tag">{{ invitation.role }}</span>
              <span class="tag">{{ invitation.status }}</span>
              <button
                matButton
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="'Revoke the invitation for ' + invitation.email"
                (click)="revoke(invitation)"
              >
                Revoke
              </button>
            </li>
          }
        </ul>
      </app-state-panel>
    }
  `,
})
export class InvitationsPage {
  private readonly api = inject(OrganizationApi);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  protected readonly errors = inject(OrganizationErrors);
  protected readonly current = inject(CurrentOrganization);

  protected readonly invitations = new Loadable<readonly InvitationDto[]>();
  protected readonly busy = signal(false);
  protected readonly allowed = computed(() => can(this.current.role(), 'view-invitations'));
  protected readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    effect(() => {
      if (this.organizationId() !== null && this.allowed()) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(keep = false): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      const error = await this.invitations.load(this.api.invitations(id), keep);
      if (error && (error.status === 403 || error.status === 404)) {
        await this.errors.handle(error);
      }
    }
  }

  protected async invited(invitation: InvitationDto): Promise<void> {
    this.toast.show(`An invitation was sent to ${invitation.email}.`);
    await this.load(true);
  }

  protected async revoke(invitation: InvitationDto): Promise<void> {
    const id = this.organizationId();
    const confirmed = await this.confirm.ask({
      title: 'Revoke invitation?',
      message: `The link that was sent to ${invitation.email} will stop working.`,
      action: 'Revoke',
    });
    if (id === null || !confirmed) {
      return;
    }

    this.busy.set(true);
    try {
      await firstValueFrom(this.api.revokeInvitation(id, invitation.id), { defaultValue: null });
      this.toast.show('The invitation was revoked.');
    } catch (error) {
      await this.errors.handle(error);
    } finally {
      this.busy.set(false);
    }
    await this.load(true);
  }
}
