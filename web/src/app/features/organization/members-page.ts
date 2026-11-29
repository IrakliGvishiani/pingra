import { Component, computed, effect, inject, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { Router } from '@angular/router';
import { MemberDto, Role } from '../../core/api/models';
import { OrganizationApi } from '../../core/api/organization-api';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { OrganizationsStore } from '../../core/organizations/organizations.store';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';
import { MemberList } from './member-list';

@Component({
  imports: [MatButton, StatePanel, MemberList],
  template: `
    <h1>Members</h1>
    <app-state-panel
      [loading]="members.loading()"
      [error]="members.error()"
      [empty]="members.value()?.length === 0"
      emptyText="There are no members."
      (retry)="load()"
    >
      <app-member-list
        [members]="members.value() ?? []"
        [role]="current.role()"
        [userId]="userId()"
        [busy]="action.busy()"
        (changeRole)="changeRole($event.member, $event.role)"
        (remove)="remove($event)"
      />
    </app-state-panel>
    <button matButton="outlined" type="button" [disabled]="action.busy()" (click)="leave()">Leave organization</button>
  `,
})
export class MembersPage {
  private readonly api = inject(OrganizationApi);
  private readonly auth = inject(AuthService);
  private readonly store = inject(OrganizationsStore);
  private readonly errors = inject(OrganizationErrors);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);
  protected readonly current = inject(CurrentOrganization);

  protected readonly members = new Loadable<readonly MemberDto[]>();
  protected readonly action = new Submission(null, (error) => this.errors.handle(error));
  protected readonly userId = computed(() => this.auth.claims()?.userId ?? null);
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    // Also when the switcher changes the organization while this page stays open.
    effect(() => {
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  private requireId(): string {
    return this.current.organization()!.id;
  }

  protected load(keep = false): Promise<unknown> {
    const id = this.organizationId();
    return id === null ? Promise.resolve() : this.members.load(this.api.members(id), keep);
  }

  protected async changeRole(member: MemberDto, role: Role): Promise<void> {
    const own = member.userId === this.userId();
    const confirmed =
      !own ||
      (await this.confirm.ask({
        title: 'Change your own role?',
        message: `You will be ${role} and may lose the right to undo this.`,
        action: 'Change my role',
      }));
    if (confirmed) {
      const done = await this.action.run(() => this.api.changeRole(this.requireId(), member.userId, role));
      if (done) {
        this.toast.show(`${member.displayName} is now ${role}.`);
      }
      if (done && own) {
        await this.afterOwnChange();
      }
    }
    // Also after a refusal or a cancel: the select must show the real role again.
    await this.load(false);
  }

  protected async remove(member: MemberDto): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Remove member?',
      message: `${member.displayName} (${member.email}) will lose access to this organization.`,
      action: 'Remove',
    });
    if (confirmed) {
      if (await this.action.run(() => this.api.removeMember(this.requireId(), member.userId))) {
        this.toast.show(`${member.displayName} was removed.`);
      }
      await this.load(true);
    }
  }

  protected async leave(): Promise<void> {
    const name = this.current.organization()?.name ?? '';
    const confirmed = await this.confirm.ask({
      title: `Leave ${name}?`,
      message: 'You will lose access until someone invites you again.',
      action: 'Leave',
    });
    if (confirmed && (await this.action.run(() => this.api.leave(this.requireId())))) {
      this.toast.show(`You left ${name}.`);
      this.current.clear();
      await this.store.refresh().catch(() => undefined);
      await this.router.navigateByUrl('/');
    }
  }

  private async afterOwnChange(): Promise<void> {
    await this.current.reload().catch((error: unknown) => this.errors.handle(error));
    await this.store.refresh().catch(() => undefined);
  }
}
