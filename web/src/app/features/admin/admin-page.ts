import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatFormField, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { firstValueFrom, of } from 'rxjs';
import { AdminApi } from '../../core/api/admin-api';
import { ApiError } from '../../core/api/api-error';
import { errorMessage } from '../../core/api/error-messages';
import { Page, PlanLimitsDto, PlatformOrganizationDto } from '../../core/api/models';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { ToastService } from '../../core/ui/toast.service';

const PAGE_SIZE = 20;

/**
 * Operating the platform: every organization and its plan (docs/plans.md). Only platform admins reach this page, and the API
 * checks the flag again on every request. Plans are assigned here; there is no payment of any kind.
 */
@Component({
  imports: [DatePipe, MatButton, MatFormField, MatLabel, MatInput, StatePanel],
  template: `
    <h1>Platform admin</h1>
    <p class="lead">
      Every organization of this installation. A plan change applies to the next request. A downgrade deletes nothing: creations
      above the new limits are refused, and retention and the request limit follow the new plan.
    </p>

    <app-state-panel
      [loading]="organizations.loading() || plans.loading()"
      [error]="organizations.error() ?? plans.error()"
      [empty]="organizations.value()?.items?.length === 0"
      emptyText="No organization yet."
      (retry)="load()"
    >
      <ul class="rows">
        @for (organization of organizations.value()?.items; track organization.id) {
          <li data-organization>
            <div class="main">
              <strong>{{ organization.name }}</strong> <code>{{ organization.slug }}</code>
              <div class="sub">
                {{ organization.ownerEmail ?? 'No owner' }} · {{ organization.monitorCount }} monitors · since
                {{ organization.createdAt | date: 'mediumDate' }}
              </div>
            </div>
            <mat-form-field subscriptSizing="dynamic">
              <mat-label>Plan</mat-label>
              <select
                matNativeControl
                [attr.aria-label]="'Plan of ' + organization.name"
                [value]="chosen(organization)"
                [disabled]="busy() !== null"
                (change)="choose(organization, $any($event.target).value)"
              >
                @for (plan of plans.value(); track plan.id) {
                  <option [value]="plan.name" [selected]="plan.name === chosen(organization)">{{ plan.name }}</option>
                }
              </select>
            </mat-form-field>
            <button
              matButton="outlined"
              type="button"
              data-change
              [disabled]="busy() !== null || chosen(organization) === organization.planName"
              [attr.aria-label]="'Change the plan of ' + organization.name"
              (click)="change(organization)"
            >
              Change
            </button>
          </li>
        }
      </ul>

      @if (pages() > 1) {
        <nav class="pager" aria-label="Pages">
          <button matButton type="button" data-previous [disabled]="page() === 1" (click)="go(page() - 1)">Previous</button>
          <span>Page {{ page() }} of {{ pages() }}</span>
          <button matButton type="button" data-next [disabled]="page() === pages()" (click)="go(page() + 1)">Next</button>
        </nav>
      }
    </app-state-panel>
  `,
  styles: `
    .lead {
      color: var(--mat-sys-on-surface-variant);
      max-width: 48rem;
    }
    .rows {
      list-style: none;
      margin: 0;
      padding: 0;
    }
    li {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.75rem;
      padding: 0.75rem 0;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
    }
    .main {
      flex: 1 1 16rem;
    }
    .sub {
      color: var(--mat-sys-on-surface-variant);
    }
    .pager {
      display: flex;
      align-items: center;
      gap: 0.75rem;
      padding-top: 1rem;
    }
  `,
})
export class AdminPage {
  private readonly api = inject(AdminApi);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);

  protected readonly organizations = new Loadable<Page<PlatformOrganizationDto>>();
  protected readonly plans = new Loadable<readonly PlanLimitsDto[]>();
  protected readonly page = signal(1);
  protected readonly pages = computed(() => Math.max(1, Math.ceil((this.organizations.value()?.totalCount ?? 0) / PAGE_SIZE)));
  /** The organization whose plan is being changed. */
  protected readonly busy = signal<string | null>(null);
  private readonly choices = signal<Readonly<Record<string, string>>>({});

  constructor() {
    void this.load();
  }

  protected chosen(organization: PlatformOrganizationDto): string {
    return this.choices()[organization.id] ?? organization.planName;
  }

  protected choose(organization: PlatformOrganizationDto, plan: string): void {
    this.choices.update((all) => ({ ...all, [organization.id]: plan }));
  }

  protected async load(): Promise<void> {
    await Promise.all([this.plans.load(this.api.plans()), this.loadPage()]);
  }

  protected async go(page: number): Promise<void> {
    this.page.set(page);
    await this.loadPage();
  }

  protected async change(organization: PlatformOrganizationDto): Promise<void> {
    const target = this.chosen(organization);
    const confirmed = await this.confirm.ask({
      title: `Change the plan of ${organization.name}?`,
      message: `${organization.name} moves from ${organization.planName} to ${target}. ${this.consequences(organization.planName, target)}`,
      action: 'Change plan',
    });
    if (!confirmed) {
      return;
    }

    this.busy.set(organization.id);
    try {
      const changed = await firstValueFrom(this.api.changePlan(organization.id, target));
      this.replace(changed);
      this.toast.show(`${changed.name} now has the ${changed.planName} plan.`);
    } catch (cause) {
      this.toast.show(errorMessage(ApiError.from(cause)));
    } finally {
      this.busy.set(null);
    }
  }

  private consequences(from: string, to: string): string {
    const all = this.plans.value() ?? [];
    const before = all.find((p) => p.name === from);
    const after = all.find((p) => p.name === to);
    if (before === undefined || after === undefined || after.maxMonitors >= before.maxMonitors) {
      return 'The new limits apply at once.';
    }
    return (
      `Nothing is deleted or paused: new monitors, channels, API keys and status pages above the ${to} limits are refused, ` +
      `raw results are kept for ${after.rawRetentionDays} days and API keys share ${after.apiRequestsPerMinute} requests per minute.`
    );
  }

  private async loadPage(): Promise<void> {
    await this.organizations.load(this.api.organizations(this.page(), PAGE_SIZE), true);
  }

  private replace(changed: PlatformOrganizationDto): void {
    const current = this.organizations.value();
    if (current !== null) {
      void this.organizations.refresh(of({ ...current, items: current.items.map((o) => (o.id === changed.id ? changed : o)) }));
    }
    this.choices.update((all) => {
      const rest = { ...all };
      delete rest[changed.id];
      return rest;
    });
  }
}
