import { createLineChart, themeColor } from './line-chart';

describe('Line chart', () => {
  let host: HTMLElement;
  let canvas: HTMLCanvasElement;

  beforeEach(() => {
    host = document.createElement('div');
    host.style.cssText = 'width: 300px; height: 150px; position: relative';
    for (const [name, value] of [
      ['--mat-sys-primary', 'light-dark(rgb(0, 0, 255), rgb(0, 255, 255))'],
      ['--mat-sys-error', 'light-dark(rgb(255, 0, 0), rgb(255, 128, 128))'],
      ['--mat-sys-on-surface-variant', 'rgb(10, 20, 30)'],
      ['--mat-sys-outline-variant', 'rgb(200, 200, 200)'],
    ]) {
      host.style.setProperty(name, value);
    }
    canvas = host.appendChild(document.createElement('canvas'));
    document.body.appendChild(host);
  });

  afterEach(() => host.remove());

  it('turns a theme color into one that a canvas understands, in both themes', () => {
    host.style.colorScheme = 'light';
    expect(themeColor(canvas, '--mat-sys-primary')).toBe('rgb(0, 0, 255)');
    host.style.colorScheme = 'dark';
    expect(themeColor(canvas, '--mat-sys-primary')).toBe('rgb(0, 255, 255)');
    expect(canvas.style.color).toBe('');
  });

  for (const [scheme, line, failed] of [
    ['light', [0, 0, 255], [255, 0, 0]],
    ['dark', [0, 255, 255], [255, 128, 128]],
  ] as const) {
    it(`draws in the colors of the ${scheme} theme, failures differently`, () => {
      host.style.colorScheme = scheme;
      const chart = createLineChart(canvas);
      chart.update([
        { label: 'a', value: 10, failed: false },
        { label: 'b', value: 20, failed: true },
        { label: 'c', value: null, failed: true },
      ]);
      const pixels = canvas.getContext('2d')!.getImageData(0, 0, canvas.width, canvas.height).data;
      const count = ([r, g, b]: readonly number[]) => {
        let found = 0;
        for (let i = 0; i < pixels.length; i += 4) {
          if (pixels[i] === r && pixels[i + 1] === g && pixels[i + 2] === b && pixels[i + 3] === 255) found++;
        }
        return found;
      };
      expect(count(line)).toBeGreaterThan(20);
      expect(count(failed)).toBeGreaterThan(10);
      expect(count([0, 0, 0])).toBe(0);
      chart.destroy();
    });
  }
});
