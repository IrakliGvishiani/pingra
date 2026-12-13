import { Component, computed, input } from '@angular/core';

/** Simple line icons drawn for Pingra (24x24). */
const PATHS = {
  menu: 'M4 7h16M4 12h16M4 17h16',
  expand: 'M7 10l5 5 5-5',
  overview: 'M4 13h6V4H4zM14 20h6v-9h-6zM4 20h6v-4H4zM14 8h6V4h-6z',
  monitors: 'M3 12h4l3-7 4 14 3-7h4',
  incidents: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 7.5V12l3 2',
  channels: 'M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15zM10 20.5h4',
  members: 'M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM3 20c0-3.3 2.7-6 6-6s6 2.7 6 6M16 4.5a3.5 3.5 0 0 1 0 6.5M18 14.5c1.8.9 3 2.9 3 5.5',
  invitations: 'M4 6h16v12H4zM4 7l8 6 8-6',
  settings: 'M4 8h9M17 8h3M4 16h3M11 16h9M15 5.5v5M9 13.5v5',
  person: 'M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21c0-4.4 3.6-7 8-7s8 2.6 8 7',
  more: 'M12 5.5v.01M12 12v.01M12 18.5v.01',
  add: 'M12 5v14M5 12h14',
  check: 'M5 12.5l4.5 4.5L19 7.5',
  status: 'M4 5h16v14H4zM7 15v-3M10 15V9M13 15v-5M16 15v-2',
  alert: 'M12 4L2.5 20h19zM12 10v4M12 17v.01',
  key: 'M16 7a4 4 0 1 0-8 0 4 4 0 0 0 8 0zM12 11v10M12 16h4M12 19h3',
  requests: 'M4 12h12M12 7l5 5-5 5M20 5v14',
  close: 'M6 6l12 12M18 6L6 18',
} as const;

export type IconName = keyof typeof PATHS;

@Component({
  selector: 'app-icon',
  template: `<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path [attr.d]="path()" /></svg>`,
  styles: `
    :host {
      display: inline-flex;
      width: 1.5rem;
      height: 1.5rem;
      flex: none;
      vertical-align: middle;
    }
    svg {
      width: 100%;
      height: 100%;
      fill: none;
      stroke: currentColor;
      stroke-width: 2;
      stroke-linecap: round;
      stroke-linejoin: round;
    }
  `,
})
export class Icon {
  readonly name = input.required<IconName>();
  protected readonly path = computed(() => PATHS[this.name()]);
}
