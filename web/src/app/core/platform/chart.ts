import { InjectionToken } from '@angular/core';

export interface ChartPoint {
  readonly label: string;
  /** Null when no answer arrived. */
  readonly value: number | null;
  readonly failed: boolean;
}

/** A period drawn as a shaded band over the buckets from index `from` to `to` (inclusive), explained in the tooltip. */
export interface ChartBand {
  readonly from: number;
  readonly to: number;
  readonly label: string;
}

export interface ChartHandle {
  update(points: readonly ChartPoint[], bands?: readonly ChartBand[]): void;
  destroy(): void;
}

export type ChartFactory = (canvas: HTMLCanvasElement) => ChartHandle;

/** Draws charts. The library is loaded with the first chart, and tests replace it. */
export const CHART_LOADER = new InjectionToken<() => Promise<ChartFactory>>('ChartLoader', {
  providedIn: 'root',
  factory: () => () => import('./line-chart').then((m) => m.createLineChart),
});
