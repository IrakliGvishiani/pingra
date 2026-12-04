import { TestBed } from '@angular/core/testing';
import { words } from '../../../testing/fakes';
import { Figure, FigureList } from './figure-list';

describe('Figure list', () => {
  async function show(items: readonly Figure[]): Promise<HTMLElement> {
    const fixture = TestBed.createComponent(FigureList);
    fixture.componentRef.setInput('items', items);
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('shows each figure as a term and its value, in order', async () => {
    const element = await show([
      { label: 'Uptime', value: '99.5 %' },
      { label: 'Checks', value: 0 },
    ]);
    expect([...element.querySelectorAll('dl > div')].map((d) => words(d))).toEqual([
      'Uptime 99.5 %',
      'Checks 0',
    ]);
    expect(element.querySelectorAll('dt').length).toBe(2);
    expect(element.querySelector('dl')!.classList).toContain('limits');
  });

  it('explains a figure only where there is a hint', async () => {
    const element = await show([
      { label: 'p95', value: '120 ms', hint: '95% of checks were faster than this' },
      { label: 'Checks', value: 3 },
    ]);
    const terms = [...element.querySelectorAll('dt')];
    expect(terms.map((t) => t.getAttribute('title'))).toEqual([
      '95% of checks were faster than this',
      null,
    ]);
  });

  it('shows nothing for no figures', async () => {
    const element = await show([]);
    expect(element.querySelectorAll('dt').length).toBe(0);
  });
});
