import { Component, DestroyRef, ElementRef, computed, effect, inject, input, viewChild } from '@angular/core';
import { ChartPointDto, ChartResolution, MonitorChartDto } from '../../core/api/models';
import { CHART_LOADER, ChartBand, ChartHandle, ChartPoint } from '../../core/platform/chart';
import { formatDuration } from '../../core/ui/duration';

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

/**
 * Each incident as a band over the buckets it touched, the oldest first. An incident that began before the chart starts at
 * the first bucket; one that is still open reaches the end and says "ongoing", with its duration until now.
 */
export function incidentBands(chart: MonitorChartDto, now: Date): ChartBand[] {
  const starts = chart.points.map((p) => Date.parse(p.start));
  if (starts.length === 0) {
    return [];
  }
  const indexOf = (time: number) => {
    let index = 0;
    while (index + 1 < starts.length && starts[index + 1] <= time) {
      index++;
    }
    return index;
  };
  const end = Date.parse(chart.to);
  return [...chart.incidents]
    .sort((a, b) => Date.parse(a.startedAt) - Date.parse(b.startedAt))
    .map((incident) => {
      const started = Date.parse(incident.startedAt);
      const resolved = incident.resolvedAt === null ? null : Date.parse(incident.resolvedAt);
      const until = incident.resolvedAt === null ? 'ongoing' : bucketLabel(incident.resolvedAt, 'Hour');
      const duration = formatDuration((resolved ?? now.getTime()) - started);
      return {
        from: indexOf(started),
        to: indexOf(Math.min(resolved ?? end, end)),
        label: `Incident (${incident.cause}): ${bucketLabel(incident.startedAt, 'Hour')} – ${until}, ${duration}`,
      };
    });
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
  readonly bands = input<readonly ChartBand[]>([]);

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
    const incidents = this.bands().length;
    return `Average response time per ${unit}: ${points.length} points, ${gaps} without checks (shown as gaps), ${failed} with failed checks, ${incidents === 1 ? '1 incident shown as a band' : `${incidents} incidents shown as bands`}.`;
  });

  constructor() {
    effect(() => {
      const points = this.shown();
      const bands = this.bands();
      const canvas = this.canvas().nativeElement;
      this.chart ??= this.load().then((create) => create(canvas));
      void this.chart.then(
        (chart) => (this.destroyed ? undefined : chart.update(points, bands)),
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
