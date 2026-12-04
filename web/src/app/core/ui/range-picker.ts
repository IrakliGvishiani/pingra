import { Component, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { ChartRange } from '../api/models';

export const CHART_RANGES: readonly { value: ChartRange; label: string }[] = [
  { value: '24h', label: '24 hours' },
  { value: '7d', label: '7 days' },
  { value: '30d', label: '30 days' },
  { value: '90d', label: '90 days' },
];

/** Presentational: picks one of the chart ranges. The picked one is pressed. */
@Component({
  selector: 'app-range-picker',
  imports: [MatButton],
  template: `
    <div class="inline" role="group" aria-label="Range">
      @for (option of ranges; track option.value) {
        <button matButton="outlined" type="button" [attr.aria-pressed]="option.value === value()" (click)="picked.emit(option.value)">
          {{ option.label }}
        </button>
      }
    </div>
  `,
  styles: `
    [aria-pressed='true'] {
      --mat-button-outlined-outline-color: var(--mat-sys-primary);
      font-weight: 700;
    }
  `,
})
export class RangePicker {
  readonly value = input.required<ChartRange>();
  readonly picked = output<ChartRange>();
  protected readonly ranges = CHART_RANGES;
}
