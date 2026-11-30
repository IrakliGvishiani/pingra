import { Component, DestroyRef, ElementRef, computed, effect, inject, input, viewChild } from '@angular/core';
import { CheckResultDto } from '../../core/api/models';
import { CHART_LOADER, ChartHandle, ChartPoint } from '../../core/platform/chart';

/** Presentational: the response times of some results, the oldest on the left. */
@Component({
  selector: 'app-response-chart',
  template: `<div class="frame"><canvas #canvas role="img" [attr.aria-label]="description()"></canvas></div>`,
  styles: `
    .frame {
      position: relative;
      height: 14rem;
    }
  `,
})
export class ResponseChart {
  /** The newest first, as the API sends them. */
  readonly results = input.required<readonly CheckResultDto[]>();

  private readonly canvas = viewChild.required<ElementRef<HTMLCanvasElement>>('canvas');
  private readonly load = inject(CHART_LOADER);
  private chart: Promise<ChartHandle> | null = null;
  private destroyed = false;

  private readonly points = computed<readonly ChartPoint[]>(() =>
    [...this.results()].reverse().map((r) => ({
      label: new Date(r.checkedAt).toLocaleTimeString(),
      value: r.responseMs,
      failed: !r.success,
    })),
  );

  protected readonly description = computed(() => {
    const times = this.points().flatMap((p) => (p.value === null ? [] : [p.value]));
    const failures = this.points().filter((p) => p.failed).length;
    const range = times.length === 0 ? 'no response times' : `${Math.min(...times)} to ${Math.max(...times)} ms`;
    return `Response times of the last ${this.points().length} checks: ${range}, ${failures} failed. The table below has the same data.`;
  });

  constructor() {
    effect(() => {
      const points = this.points();
      const canvas = this.canvas().nativeElement;
      this.chart ??= this.load().then((create) => create(canvas));
      void this.chart.then(
        (chart) => (this.destroyed ? undefined : chart.update(points)),
        () => undefined, // The library did not load. The description and the table remain.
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
