import { CategoryScale, Chart, LineController, LineElement, LinearScale, Plugin, PointElement, Tooltip } from 'chart.js';
import { ChartBand, ChartFactory, ChartPoint } from './chart';

Chart.register(CategoryScale, LineController, LineElement, LinearScale, PointElement, Tooltip);

/**
 * Theme variables contain light-dark(), which a canvas does not understand. As the color of an element the browser
 * resolves it.
 */
export function themeColor(element: HTMLElement, name: string): string {
  element.style.color = `var(${name})`;
  const resolved = getComputedStyle(element).color;
  element.style.removeProperty('color');
  return resolved;
}

/** Follows the theme of the page when it is drawn. */
export const createLineChart: ChartFactory = (canvas) => {
  const color = (name: string) => themeColor(canvas, name);
  const line = color('--mat-sys-primary');
  const failed = color('--mat-sys-error');
  const text = color('--mat-sys-on-surface-variant');
  const grid = color('--mat-sys-outline-variant');
  let shown: readonly ChartPoint[] = [];
  let bands: readonly ChartBand[] = [];

  /** Shades the buckets of each band behind the line. */
  const shading: Plugin<'line'> = {
    id: 'bands',
    beforeDatasetsDraw: (target) => {
      const { ctx, chartArea, scales } = target;
      const x = scales['x'];
      const half = shown.length > 1 ? Math.abs(x.getPixelForValue(1) - x.getPixelForValue(0)) / 2 : (chartArea.right - chartArea.left) / 2;
      ctx.save();
      ctx.fillStyle = failed;
      ctx.globalAlpha = 0.15;
      for (const band of bands) {
        const left = Math.max(chartArea.left, x.getPixelForValue(band.from) - half);
        const right = Math.min(chartArea.right, x.getPixelForValue(band.to) + half);
        ctx.fillRect(left, chartArea.top, right - left, chartArea.bottom - chartArea.top);
      }
      ctx.restore();
    },
  };

  const chart = new Chart<'line', (number | null)[], string>(canvas, {
    type: 'line',
    data: { labels: [], datasets: [] },
    options: {
      animation: false,
      responsive: true,
      maintainAspectRatio: false,
      scales: {
        x: { ticks: { color: text, maxTicksLimit: 6, maxRotation: 0 }, grid: { display: false } },
        y: { beginAtZero: true, ticks: { color: text }, grid: { color: grid }, title: { display: true, text: 'ms', color: text } },
      },
      interaction: { mode: 'index', intersect: false },
      plugins: {
        tooltip: {
          callbacks: {
            label: (item) => `${item.formattedValue} ms${shown[item.dataIndex]?.failed ? ', failed' : ''}`,
            // Hovering a bucket inside a band explains the incident: start, end or ongoing, duration.
            afterBody: (items) => bands.filter((b) => items.some((i) => i.dataIndex >= b.from && i.dataIndex <= b.to)).map((b) => b.label),
          },
        },
      },
    },
    plugins: [shading],
  });

  return {
    update(points, next = []) {
      shown = points;
      bands = next;
      chart.data = {
        labels: points.map((p) => p.label),
        datasets: [
          {
            // A failure without an answer is marked at the bottom.
            data: points.map((p) => p.value ?? (p.failed ? 0 : null)),
            borderColor: line,
            borderWidth: 2,
            pointBackgroundColor: points.map((p) => (p.failed ? failed : line)),
            pointBorderColor: points.map((p) => (p.failed ? failed : line)),
            pointRadius: points.map((p) => (p.failed ? 5 : 2)),
            pointStyle: points.map((p) => (p.failed ? 'rectRot' : 'circle')),
          },
        ],
      };
      chart.update();
    },
    destroy: () => chart.destroy(),
  };
};
