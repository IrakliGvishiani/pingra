import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MonitorApi } from '../../core/api/monitor-api';
import { ChartRange, MonitorChartDto } from '../../core/api/models';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { HistoryChart } from './history-chart';

export const CHART_RANGES: readonly { value: ChartRange; label: string }[] = [
  { value: '24h', label: '24 hours' },
  { value: '7d', label: '7 days' },
  { value: '30d', label: '30 days' },
  { value: '90d', label: '90 days' },
];

const RESOLUTIONS = { Raw: 'raw results', Hour: 'hourly rollups', Day: 'daily rollups' } as const;

/** The history of a monitor over a range that the user picks. A new version is read without hiding what is shown. */
@Component({
  selector: 'app-monitor-history',
  imports: [MatButton, StatePanel, HistoryChart],
  template: `
    <section aria-labelledby="history">
      <h2 id="history">History</h2>
      <div class="inline" role="group" aria-label="Range">
        @for (option of ranges; track option.value) {
          <button matButton="outlined" type="button" [attr.aria-pressed]="option.value === range()" (click)="range.set(option.value)">
            {{ option.label }}
          </button>
        }
      </div>
      <app-state-panel
        [loading]="chart.loading()"
        [error]="chart.error()"
        [empty]="chart.value()?.summary?.checks === 0"
        emptyText="No checks in this period."
        (retry)="load()"
      >
        @if (chart.value(); as c) {
          <dl class="limits">
            @for (tile of tiles(); track tile.label) {
              <div>
                <dt [attr.title]="tile.hint ?? null">{{ tile.label }}</dt>
                <dd>{{ tile.value }}</dd>
              </div>
            }
          </dl>
          <app-history-chart [points]="c.points" [resolution]="c.resolution" />
          <p class="note">{{ note() }}</p>
        }
      </app-state-panel>
    </section>
  `,
  styles: `
    [aria-pressed='true'] {
      --mat-button-outlined-outline-color: var(--mat-sys-primary);
      font-weight: 700;
    }
    .note {
      color: var(--mat-sys-on-surface-variant);
      font: var(--mat-sys-body-small);
    }
  `,
})
export class MonitorHistory {
  readonly organizationId = input.required<string>();
  readonly monitorId = input.required<string>();
  /** Counts up when there may be something new. */
  readonly version = input(0);

  private readonly api = inject(MonitorApi);
  protected readonly ranges = CHART_RANGES;
  protected readonly range = signal<ChartRange>('24h');
  protected readonly chart = new Loadable<MonitorChartDto>();
  protected readonly tiles = computed(() => {
    const summary = this.chart.value()?.summary;
    const ms = (value: number | null | undefined) => (value === null || value === undefined ? '–' : `${value} ms`);
    return summary
      ? [
          { label: 'Uptime', value: summary.uptimePercent === null ? 'no data' : `${summary.uptimePercent} %` },
          { label: 'Checks', value: summary.checks },
          { label: 'Failed', value: summary.failures },
          { label: 'Average', value: ms(summary.averageMs) },
          { label: 'p95', value: ms(summary.p95Ms), hint: '95% of checks were faster than this' },
          { label: 'Incidents', value: this.chart.value()!.incidents.length },
        ]
      : [];
  });
  protected readonly note = computed(() => {
    const chart = this.chart.value();
    if (!chart) {
      return '';
    }
    const estimate = chart.resolution === 'Raw' ? '' : ' Percentiles of rollups are estimates (at most 7.5 % off).';
    return `From ${RESOLUTIONS[chart.resolution]}. Gaps in the line are periods without checks.${estimate}`;
  });
  private shown = '';

  constructor() {
    effect(() => {
      const key = `${this.organizationId()}/${this.monitorId()}/${this.range()}`;
      this.version();
      untracked(() => {
        if (this.shown !== key) {
          this.shown = key;
          void this.load();
        } else {
          void this.chart.refresh(this.request());
        }
      });
    });
  }

  protected load(): Promise<unknown> {
    return this.chart.load(this.request());
  }

  private request() {
    return this.api.chart(this.organizationId(), this.monitorId(), this.range());
  }
}
