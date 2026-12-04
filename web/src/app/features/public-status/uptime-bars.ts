import { Component, computed, input, signal } from '@angular/core';
import { PublicDayDto } from '../../core/api/models';

export type BarLevel = 'none' | 'good' | 'minor' | 'major';

/** A day without checks is no data, not a good day. */
export function barLevel(day: PublicDayDto): BarLevel {
  if (day.checks === 0 || day.uptimePercent === null) {
    return 'none';
  }
  return day.uptimePercent >= 100 ? 'good' : day.uptimePercent >= 99 ? 'minor' : 'major';
}

export function dayLabel(day: PublicDayDto): string {
  if (day.checks === 0 || day.uptimePercent === null) {
    return `${day.date}: no data`;
  }
  return `${day.date}: ${day.uptimePercent} % uptime, ${day.checks} ${day.checks === 1 ? 'check' : 'checks'}, ${day.failures} failed`;
}

/** Presentational: one bar per day. Hovering or focusing a bar shows its details; colour is never the only signal. */
@Component({
  selector: 'app-uptime-bars',
  template: `
    <ol [attr.aria-label]="'Uptime of ' + name() + ' on each of the last ' + days().length + ' days'">
      @for (bar of bars(); track bar.day.date) {
        <li
          tabindex="0"
          [class]="bar.level"
          [attr.aria-label]="bar.label"
          (mouseenter)="shown.set(bar.label)"
          (focus)="shown.set(bar.label)"
          (mouseleave)="shown.set(null)"
          (blur)="shown.set(null)"
        ></li>
      }
    </ol>
    <p class="details" data-day-details aria-live="polite">{{ shown() ?? 'Point at a day for its details.' }}</p>
  `,
  styles: `
    ol {
      display: flex;
      gap: 2px;
      margin: 0;
      padding: 0;
      list-style: none;
      height: 2.25rem;
    }
    li {
      flex: 1 1 0;
      min-width: 2px;
      border-radius: 2px;
      background: var(--mat-sys-outline-variant);
    }
    li:focus-visible {
      outline: 2px solid var(--mat-sys-primary);
      outline-offset: 2px;
    }
    li.good {
      background: var(--mat-sys-primary);
    }
    li.minor {
      background: var(--mat-sys-tertiary);
    }
    li.major {
      background: var(--mat-sys-error);
    }
    .details {
      min-height: 1.25rem;
      margin: 0.25rem 0 0;
      color: var(--mat-sys-on-surface-variant);
      font: var(--mat-sys-body-small);
    }
  `,
})
export class UptimeBars {
  readonly name = input.required<string>();
  readonly days = input.required<readonly PublicDayDto[]>();
  protected readonly shown = signal<string | null>(null);
  protected readonly bars = computed(() => this.days().map((day) => ({ day, level: barLevel(day), label: dayLabel(day) })));
}
