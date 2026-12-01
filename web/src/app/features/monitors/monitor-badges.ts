import { Component, input } from '@angular/core';
import { MonitorState } from '../../core/api/models';

@Component({
  selector: 'app-monitor-badges',
  template: `
    <span class="tag" [class.up]="state() === 'Up'" [class.down]="state() === 'Down'">{{ state() }}</span>
    @if (needsSecretReentry()) {
      <span class="tag down" title="Pingra could not read the secret settings. Re-enter the secret headers.">Secrets unreadable</span>
    }
    @if (isPaused()) {
      <span class="tag">Paused</span>
    }
  `,
  styles: `
    :host {
      display: inline-flex;
      flex-wrap: wrap;
      gap: 0.5rem;
    }
    .up {
      background: var(--mat-sys-tertiary-container);
      color: var(--mat-sys-on-tertiary-container);
    }
    .down {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class MonitorBadges {
  readonly state = input.required<MonitorState>();
  readonly isPaused = input.required<boolean>();
  readonly needsSecretReentry = input(false);
}
