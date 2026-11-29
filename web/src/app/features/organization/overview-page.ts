import { Component, computed, effect, inject, untracked } from '@angular/core';
import { MatCardModule } from '@angular/material/card';
import { RouterLink } from '@angular/router';
import { MonitorApi } from '../../core/api/monitor-api';
import { MonitorListDto } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';

@Component({
  imports: [MatCardModule, RouterLink, StatePanel],
  template: `
    <h1>{{ organization()?.name }}</h1>
    <app-state-panel [loading]="monitors.loading()" [error]="monitors.error()" (retry)="load()">
      <div class="cards">
        @for (card of cards(); track card.label) {
          <mat-card appearance="outlined">
            <mat-card-header><mat-card-title>{{ card.label }}</mat-card-title></mat-card-header>
            <mat-card-content><p class="count">{{ card.value }}</p></mat-card-content>
          </mat-card>
        }
      </div>
      <p>
        {{ usage() }} <a [routerLink]="['/o', organization()?.slug, 'monitors']">Show monitors</a>
      </p>
    </app-state-panel>
    <section aria-labelledby="plan">
      <h2 id="plan">Plan: {{ organization()?.plan?.name }}</h2>
      <dl class="limits">
        @for (limit of limits(); track limit.label) {
          <div>
            <dt>{{ limit.label }}</dt>
            <dd>{{ limit.value }}</dd>
          </div>
        }
      </dl>
    </section>
  `,
  styles: `
    .count {
      margin: 0;
      font: var(--mat-sys-headline-medium);
    }
  `,
})
export class OverviewPage {
  private readonly api = inject(MonitorApi);
  private readonly errors = inject(OrganizationErrors);
  protected readonly organization = inject(CurrentOrganization).organization;

  protected readonly monitors = new Loadable<MonitorListDto>();
  private readonly organizationId = computed(() => this.organization()?.id ?? null);
  private readonly summary = computed(() => this.monitors.value()?.summary ?? null);
  protected readonly cards = computed(() => {
    const summary = this.summary();
    return summary
      ? [
          { label: 'Monitors', value: summary.total },
          { label: 'Up', value: summary.up },
          { label: 'Down', value: summary.down },
          { label: 'Unknown', value: summary.unknown },
          { label: 'Paused', value: summary.paused },
        ]
      : [];
  });
  protected readonly usage = computed(() => {
    const summary = this.summary();
    return summary ? `${summary.total} of ${summary.limit} monitors used.` : '';
  });
  protected readonly limits = computed(() => {
    const plan = this.organization()?.plan;
    return plan
      ? [
          { label: 'Monitors', value: plan.maxMonitors },
          { label: 'Shortest interval', value: `${plan.minIntervalSeconds} s` },
          { label: 'Raw results kept', value: `${plan.rawRetentionDays} days` },
          { label: 'Alert channels', value: plan.maxChannels },
          { label: 'API keys', value: plan.maxApiKeys },
          { label: 'Status pages', value: plan.maxStatusPages },
        ]
      : [];
  });

  constructor() {
    effect(() => {
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      // Only the summary is needed, and it comes with every page.
      const error = await this.monitors.load(this.api.list(id, { page: 1, pageSize: 1 }));
      if (error?.status === 404) {
        await this.errors.handle(error);
      }
    }
  }
}
