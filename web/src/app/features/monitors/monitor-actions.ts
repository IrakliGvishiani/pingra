import { Injectable, inject } from '@angular/core';
import { MonitorApi } from '../../core/api/monitor-api';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';

export interface MonitorRef {
  readonly id: string;
  readonly name: string;
}

/** Pause, resume and delete, as the list and the detail page offer them. Provided by the page. */
@Injectable()
export class MonitorActions {
  private readonly api = inject(MonitorApi);
  private readonly current = inject(CurrentOrganization);
  private readonly errors = inject(OrganizationErrors);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  private readonly action = new Submission(null, (error) => this.errors.handle(error));

  readonly busy = this.action.busy;

  /** True when it was done. */
  async pause(monitor: MonitorRef): Promise<boolean> {
    return this.done(await this.action.run(() => this.api.pause(this.requireId(), monitor.id)), `${monitor.name} is paused.`);
  }

  async resume(monitor: MonitorRef): Promise<boolean> {
    return this.done(await this.action.run(() => this.api.resume(this.requireId(), monitor.id)), `${monitor.name} is active again.`);
  }

  async checkNow(monitor: MonitorRef): Promise<boolean> {
    return this.done(await this.action.run(() => this.api.checkNow(this.requireId(), monitor.id)), 'A check was requested.');
  }

  /** False also when the person changed their mind. */
  async remove(monitor: MonitorRef): Promise<boolean> {
    const organizationId = this.requireId();
    const confirmed = await this.confirm.ask({
      title: `Delete ${monitor.name}?`,
      message: 'The monitor and its history will be deleted. This cannot be undone.',
      action: 'Delete',
    });
    return (
      confirmed &&
      this.done(await this.action.run(() => this.api.remove(organizationId, monitor.id)), `${monitor.name} was deleted.`)
    );
  }

  private done(result: unknown, message: string): boolean {
    if (result === null) {
      return false;
    }
    this.toast.show(message);
    return true;
  }

  private requireId(): string {
    return this.current.organization()!.id;
  }
}
