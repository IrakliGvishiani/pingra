import { Component, computed, input } from '@angular/core';
import { MatCardModule } from '@angular/material/card';
import { MonitorStatsDto } from '../../core/api/models';

/** Below this, the 95th percentile is just the slowest check. */
const MIN_FOR_P95 = 20;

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
              <dt [attr.title]="item.hint ?? null">{{ item.label }}</dt>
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
    const enough = (stats?.total ?? 0) >= MIN_FOR_P95;
    const items: { label: string; value: string | number; hint?: string }[] = [
      { label: 'Uptime', value: stats?.uptimePercent === null || stats === null ? '–' : `${stats.uptimePercent} %` },
      { label: 'Checks', value: stats?.total ?? '–' },
      { label: 'Failed', value: stats?.failures ?? '–' },
      { label: 'Average', value: ms(stats?.averageMs) },
      { label: 'Fastest', value: ms(stats?.minMs) },
      { label: 'Slowest', value: ms(stats?.maxMs) },
      { label: 'p95', value: enough ? ms(stats?.p95Ms) : 'n/a', hint: '95% of checks were faster than this' },
    ];
    return items;
  });
}
