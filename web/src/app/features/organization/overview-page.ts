import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { MatCardModule } from '@angular/material/card';
import { RouterLink } from '@angular/router';
import { IncidentApi } from '../../core/api/incident-api';
import { MonitorApi } from '../../core/api/monitor-api';
import { ChartRange, IncidentListItemDto, MonitorListDto, OrganizationChartDto, Page } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { RecentIncidents } from '../incidents/recent-incidents';
import { FigureList } from '../../core/ui/figure-list';
import { RangePicker } from '../../core/ui/range-picker';

/** A period without counted checks has no uptime: it is no data, not 100 %. */
const percent = (value: number | null) => (value === null ? 'no data' : `${value} %`);

@Component({
  imports: [FigureList, RangePicker, MatCardModule, RouterLink, StatePanel, RecentIncidents],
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
      @if (needsSecrets(); as count) {
        <p class="notice" role="alert">
          Pingra cannot read the secret settings of {{ count === 1 ? 'one monitor' : count + ' monitors' }}.
          <a [routerLink]="['/o', organization()?.slug, 'monitors']">Show monitors</a>
        </p>
      }
      <p>
        {{ usage() }} <a [routerLink]="['/o', organization()?.slug, 'monitors']">Show monitors</a>
      </p>
    </app-state-panel>
    <section aria-labelledby="uptime">
      <h2 id="uptime">Uptime</h2>
      <app-range-picker [value]="range()" (picked)="range.set(\$event)" />
      <app-state-panel [loading]="uptime.loading()" [error]="uptime.error()" (retry)="loadUptime()">
        <app-figure-list [items]="uptimeFigures()" />
        <table>
          <thead>
            <tr>
              <th scope="col">Monitor</th>
              <th scope="col">Checks</th>
              <th scope="col">Uptime</th>
            </tr>
          </thead>
          <tbody>
            \@for (row of uptimeRows(); track row.id) {
              <tr>
                <td><a [routerLink]="['/o', organization()?.slug, 'monitors', row.id]">{{ row.name }}</a></td>
                <td>{{ row.checks }}</td>
                <td>{{ row.uptime }}</td>
              </tr>
            }
          </tbody>
        </table>
      </app-state-panel>
    </section>
    @if (organization(); as org) {
      <app-recent-incidents [organizationId]="org.id" [slug]="org.slug" />
    }
    <section aria-labelledby="plan">
      <h2 id="plan">Plan: {{ organization()?.plan?.name }}</h2>
      <app-figure-list [items]="limits()" />
    </section>
  `,
  styles: `
    .notice {
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
    .notice a {
      color: inherit;
    }
    .count {
      margin: 0;
      font: var(--mat-sys-headline-medium);
    }
  `,
})
export class OverviewPage {
  private readonly api = inject(MonitorApi);
  private readonly incidents = inject(IncidentApi);
  private readonly errors = inject(OrganizationErrors);
  protected readonly organization = inject(CurrentOrganization).organization;

  protected readonly monitors = new Loadable<MonitorListDto>();
  protected readonly openIncidents = new Loadable<Page<IncidentListItemDto>>();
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
          { label: 'Open incidents', value: this.openIncidents.value()?.totalCount ?? '–' },
          ...(summary.needsSecretReentry > 0 ? [{ label: 'Secrets unreadable', value: summary.needsSecretReentry }] : []),
        ]
      : [];
  });
  protected readonly range = signal<ChartRange>('24h');
  protected readonly uptime = new Loadable<OrganizationChartDto>();
  protected readonly uptimeFigures = computed(() => {
    const chart = this.uptime.value();
    return chart
      ? [
          { label: 'All monitors', value: percent(chart.summary.uptimePercent) },
          { label: 'Checks', value: chart.summary.checks },
          { label: 'Incidents', value: chart.incidents },
        ]
      : [];
  });
  protected readonly uptimeRows = computed(() =>
    (this.uptime.value()?.monitors ?? []).map((m) => ({ id: m.id, name: m.name, checks: m.checks, uptime: percent(m.uptimePercent) })),
  );
  protected readonly needsSecrets = computed(() => this.summary()?.needsSecretReentry ?? 0);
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
    effect(() => {
      const id = this.organizationId();
      this.range();
      if (id !== null) {
        untracked(() => void this.loadUptime());
      }
    });
  }

  protected loadUptime(): Promise<unknown> {
    const id = this.organizationId();
    return id === null ? Promise.resolve() : this.uptime.load(this.api.chartSummary(id, this.range()));
  }

  protected async load(): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      // Only the numbers are needed, and they come with every page. Without the incidents the rest is still shown.
      const [error] = await Promise.all([
        this.monitors.load(this.api.list(id, { page: 1, pageSize: 1 })),
        this.openIncidents.load(this.incidents.list(id, { page: 1, pageSize: 1, status: 'Open' })),
      ]);
      if (error?.status === 404) {
        await this.errors.handle(error);
      }
    }
  }
}
