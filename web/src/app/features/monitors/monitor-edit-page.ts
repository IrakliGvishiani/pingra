import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { Router, RouterLink } from '@angular/router';
import { ApiError } from '../../core/api/api-error';
import { MonitorApi } from '../../core/api/monitor-api';
import { MonitorDto, MonitorInput } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { FormError } from '../../core/ui/form-error';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';
import { MonitorFields } from './monitor-fields';
import { MonitorNotify } from './monitor-notify';
import { MonitorForm, changes, createMonitorForm, toInput } from './monitor-form';

interface Editing {
  readonly form: MonitorForm;
  readonly submission: Submission;
  readonly before: MonitorInput;
  readonly monitor: MonitorDto | null;
}

/** Creates a monitor, or edits the one with the id of the route. */
@Component({
  imports: [MatButton, RouterLink, FormError, StatePanel, MonitorFields, MonitorNotify],
  template: `
    <h1>{{ id() ? 'Edit monitor' : 'New monitor' }}</h1>
    @if (!allowed()) {
      <p role="status">Your role does not allow to change monitors.</p>
    } @else {
      <app-state-panel [loading]="loading()" [error]="monitor.error()" (retry)="start()">
        @if (editing(); as edit) {
          @if (organization(); as org) {
            <form (submit)="save($event, edit)" novalidate>
              <app-monitor-fields [form]="edit.form" [plan]="org.plan" [storedInterval]="edit.monitor?.intervalSeconds ?? null" />
              <app-form-error [error]="edit.submission.error()" />
              <div class="actions">
                <button matButton="filled" type="submit" [disabled]="edit.submission.busy()">Save</button>
                <a matButton [routerLink]="back()">Cancel</a>
              </div>
            </form>
            @if (edit.monitor; as m) {
              <app-monitor-notify [organizationId]="org.id" [slug]="org.slug" [monitorId]="m.id" />
            } @else {
              <p>You can choose who is told about this monitor after it was created.</p>
            }
          }
        }
      </app-state-panel>
    }
  `,
  styles: `
    form {
      max-width: 44rem;
    }
  `,
})
export class MonitorEditPage {
  readonly id = input<string>();

  private readonly api = inject(MonitorApi);
  private readonly current = inject(CurrentOrganization);
  private readonly errors = inject(OrganizationErrors);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);

  protected readonly organization = this.current.organization;
  protected readonly monitor = new Loadable<MonitorDto>();
  protected readonly editing = signal<Editing | null>(null);
  protected readonly allowed = computed(() => can(this.current.role(), 'manage-monitors'));
  protected readonly loading = computed(() => this.editing() === null && this.monitor.error() === null);
  protected readonly back = computed(() => this.path(this.id()));
  private readonly organizationId = computed(() => this.organization()?.id ?? null);

  constructor() {
    effect(() => {
      this.id();
      if (this.organizationId() !== null && this.allowed()) {
        untracked(() => this.start());
      }
    });
  }

  protected async start(): Promise<void> {
    const organizationId = this.organizationId();
    const id = this.id();
    this.editing.set(null);
    if (organizationId === null) {
      return;
    }
    if (id === undefined) {
      this.edit(null);
      return;
    }

    const error = await this.monitor.load(this.api.get(organizationId, id));
    if (error?.status === 404 && error.code === 'not_found') {
      await this.errors.handle(error);
    }
    const monitor = this.monitor.value();
    if (monitor !== null) {
      this.edit(monitor);
    }
  }

  protected async save(event: Event, { form, submission, before, monitor }: Editing): Promise<void> {
    event.preventDefault();
    const organizationId = this.organizationId();
    if (organizationId === null) {
      return;
    }

    const input = toInput(form);
    const change = changes(before, input);
    const unchanged = monitor !== null && Object.keys(change).length === 0;
    if (unchanged && form.valid) {
      await this.router.navigateByUrl(this.path(monitor.id));
      return;
    }

    const result = await submission.run(() =>
      monitor === null ? this.api.create(organizationId, input) : this.api.update(organizationId, monitor.id, change),
    );
    if (result) {
      this.toast.show(`${result.value.name} was saved.`);
      await this.router.navigateByUrl(this.path(result.value.id));
    }
  }

  private edit(monitor: MonitorDto | null): void {
    const form = createMonitorForm(monitor, Math.max(300, this.organization()?.plan.minIntervalSeconds ?? 0));
    this.editing.set({ form, monitor, before: toInput(form), submission: new Submission(form, (error) => this.refused(error)) });
  }

  /** A reached limit is shown in the form. Everything else that is not about the fields concerns the organization. */
  private async refused(error: ApiError): Promise<void> {
    if ((error.status === 403 && error.code !== 'plan_limit_reached') || error.status === 404) {
      await this.errors.handle(error);
    }
  }

  private path(id?: string): string {
    const base = `/o/${this.organization()?.slug}/monitors`;
    return id === undefined ? base : `${base}/${id}`;
  }
}
