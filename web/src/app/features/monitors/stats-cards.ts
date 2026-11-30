import { Component, computed, input } from '@angular/core';
import { MatCardModule } from '@angular/material/card';
import { MonitorStatsDto } from '../../core/api/models';

/** Presentational: the figures of one range. */
@Component({
  selector: 'app-stats-cards',
  imports: [MatCardModule],
  template: `
    <mat-card appearance="outlined">
      <mat-card-header><mat-card-title>{{ title() }}</mat-card-title></mat-card-header>
      <mat-card-content>
        <dl class="limits">
          @for (item of items(); track item.label) {
            <div>
              <dt>{{ item.label }}</dt>
              <dd>{{ item.value }}</dd>
            </div>
          }
        </dl>
      </mat-card-content>
    </mat-card>
  `,
})
export class StatsCards {
  readonly title = input.required<string>();
  readonly stats = input.required<MonitorStatsDto | null>();

  protected readonly items = computed(() => {
    const stats = this.stats();
    const ms = (value: number | null | undefined) => (value === null || value === undefined ? '–' : `${value} ms`);
    return [
      { label: 'Uptime', value: stats?.uptimePercent === null || stats === null ? '–' : `${stats.uptimePercent} %` },
      { label: 'Checks', value: stats?.total ?? '–' },
      { label: 'Failed', value: stats?.failures ?? '–' },
      { label: 'Average', value: ms(stats?.averageMs) },
      { label: 'Fastest', value: ms(stats?.minMs) },
      { label: 'Slowest', value: ms(stats?.maxMs) },
      { label: '95 %', value: ms(stats?.p95Ms) },
    ];
  });
}
