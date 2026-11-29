import { Component, computed, inject } from '@angular/core';
import { MatCardModule } from '@angular/material/card';
import { CurrentOrganization } from '../../core/organizations/current-organization';

@Component({
  imports: [MatCardModule],
  template: `
    <h1>{{ organization()?.name }}</h1>
    <div class="cards">
      @for (card of placeholders; track card) {
        <mat-card appearance="outlined">
          <mat-card-header><mat-card-title>{{ card }}</mat-card-title></mat-card-header>
          <mat-card-content><p>Available with the first monitors.</p></mat-card-content>
        </mat-card>
      }
    </div>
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
})
export class OverviewPage {
  protected readonly organization = inject(CurrentOrganization).organization;
  protected readonly placeholders = ['Monitors', 'Uptime', 'Open incidents'];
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
}
