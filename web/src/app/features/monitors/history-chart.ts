import { Component, DestroyRef, ElementRef, computed, effect, inject, input, viewChild } from '@angular/core';
import { ChartPointDto, ChartResolution } from '../../core/api/models';
import { CHART_LOADER, ChartHandle, ChartPoint } from '../../core/platform/chart';

/** How a bucket is labelled: time of day for short ranges, the day for long ones. */
export function bucketLabel(start: string, resolution: ChartResolution): string {
  const date = new Date(start);
  return resolution === 'Day'
    ? date.toLocaleDateString([], { month: 'short', day: 'numeric' })
    : date.toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
}

/**
 * Turns buckets into points of the line. A bucket without counted checks is a gap, never a zero: the line stops there. A
 * bucket whose checks all failed without an answer is marked at the bottom.
 */
export function toChartPoints(points: readonly ChartPointDto[], resolution: ChartResolution): ChartPoint[] {
  return points.map((p) => ({
    label: bucketLabel(p.start, resolution),
    value: p.checks === 0 ? null : p.averageMs,
    failed: p.failures > 0,
  }));
}

/** Presentational: the average response time of each bucket, with gaps where nothing was checked. */
@Component({
  selector: 'app-history-chart',
  template: `<div class="frame"><canvas #canvas role="img" [attr.aria-label]="description()"></canvas></div>`,
  styles: `
    .frame {
      position: relative;
      height: 14rem;
    }
  `,
})
export class HistoryChart {
  readonly points = input.required<readonly ChartPointDto[]>();
  readonly resolution = input.required<ChartResolution>();

  private readonly canvas = viewChild.required<ElementRef<HTMLCanvasElement>>('canvas');
  private readonly load = inject(CHART_LOADER);
  private chart: Promise<ChartHandle> | null = null;
  private destroyed = false;

  private readonly shown = computed(() => toChartPoints(this.points(), this.resolution()));

  protected readonly description = computed(() => {
    const points = this.points();
    const gaps = points.filter((p) => p.checks === 0).length;
    const failed = points.filter((p) => p.failures > 0).length;
    const unit = { Raw: 'bucket of a few minutes', Hour: 'hour', Day: 'day' }[this.resolution()];
    return `Average response time per ${unit}: ${points.length} points, ${gaps} without checks (shown as gaps), ${failed} with failed checks.`;
  });

  constructor() {
    effect(() => {
      const points = this.shown();
      const canvas = this.canvas().nativeElement;
      this.chart ??= this.load().then((create) => create(canvas));
      void this.chart.then(
        (chart) => (this.destroyed ? undefined : chart.update(points)),
        () => undefined, // The library did not load. The figures above remain.
      );
    });
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      void this.chart?.then(
        (chart) => chart.destroy(),
        () => undefined,
      );
    });
  }
}
