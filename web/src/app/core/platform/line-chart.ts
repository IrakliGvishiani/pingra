import { CategoryScale, Chart, LineController, LineElement, LinearScale, PointElement, Tooltip } from 'chart.js';
import { ChartFactory, ChartPoint } from './chart';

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
      plugins: { tooltip: { callbacks: { label: (item) => `${item.formattedValue} ms${shown[item.dataIndex]?.failed ? ', failed' : ''}` } } },
    },
  });

  return {
    update(points) {
      shown = points;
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
