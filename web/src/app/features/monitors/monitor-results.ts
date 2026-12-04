import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { MonitorApi } from '../../core/api/monitor-api';
import { CheckResultDto, MonitorStatsDto, Page } from '../../core/api/models';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { ResponseChart } from './response-chart';
import { ResultsTable } from './results-table';
import { StatsCards } from './stats-cards';

const CHART_SIZE = 100;
const PAGE_SIZE = 10;

/** Loads what the checks of a monitor produced. A new version is read without hiding what is shown. */
@Component({
  selector: 'app-monitor-results',
  imports: [StatePanel, ResponseChart, ResultsTable, StatsCards],
  template: `
    <section aria-labelledby="results">
      <h2 id="results">Results</h2>
      <div class="cards">
        <app-stats-cards title="Last hour" [stats]="hour.value()" />
        <!-- Uptime, checks, failures, average and p95 of 24 hours are in the history panel. -->
        <app-stats-cards title="Last 24 hours" [stats]="day.value()" [only]="extremes" />
      </div>
      <app-state-panel
        [loading]="recent.loading() || table.loading()"
        [error]="recent.error() ?? table.error()"
        [empty]="table.value()?.totalCount === 0"
        emptyText="There are no results yet."
        (retry)="loadAll()"
      >
        <h3>Response time</h3>
        @if (recent.value(); as latest) {
          @if (latest.items.length > 0) {
            <app-response-chart [results]="latest.items" />
          }
        }
        <h3>Recent checks</h3>
        <app-results-table [results]="table.value()?.items ?? []" [page]="page()" [pages]="pages()" (go)="go($event)" />
      </app-state-panel>
    </section>
  `,
})
export class MonitorResults {
  readonly organizationId = input.required<string>();
  readonly monitorId = input.required<string>();
  /** Counts up when there may be something new. */
  readonly version = input(0);

  private readonly api = inject(MonitorApi);
  protected readonly recent = new Loadable<Page<CheckResultDto>>();
  protected readonly table = new Loadable<Page<CheckResultDto>>();
  protected readonly hour = new Loadable<MonitorStatsDto>();
  protected readonly day = new Loadable<MonitorStatsDto>();
  protected readonly extremes = ['Fastest', 'Slowest'] as const;
  protected readonly page = signal(1);
  protected readonly pages = computed(() => Math.ceil((this.table.value()?.totalCount ?? 0) / PAGE_SIZE));
  private shown: string | null = null;

  constructor() {
    effect(() => {
      const key = `${this.organizationId()}/${this.monitorId()}`;
      this.version();
      untracked(() => {
        if (this.shown !== key) {
          this.shown = key;
          this.page.set(1);
          void this.loadAll();
        } else {
          void this.refreshAll();
        }
      });
    });
  }

  protected loadAll(): Promise<unknown> {
    return Promise.all([this.recent.load(this.results(1, CHART_SIZE)), this.table.load(this.tablePage()), this.loadStats()]);
  }

  protected async go(page: number): Promise<void> {
    this.page.set(page);
    await this.table.load(this.tablePage(), true);
  }

  private refreshAll(): Promise<unknown> {
    return Promise.all([this.recent.refresh(this.results(1, CHART_SIZE)), this.table.refresh(this.tablePage()), this.loadStats()]);
  }

  /** Stats that cannot be read are shown as a dash, the results matter more. */
  private loadStats(): Promise<unknown> {
    return Promise.all(
      ([[this.hour, '1h'], [this.day, '24h']] as const).map(([target, range]) =>
        target.refresh(this.api.stats(this.organizationId(), this.monitorId(), range)),
      ),
    );
  }

  private tablePage() {
    return this.results(this.page(), PAGE_SIZE);
  }

  private results(page: number, pageSize: number) {
    return this.api.results(this.organizationId(), this.monitorId(), page, pageSize);
  }
}
