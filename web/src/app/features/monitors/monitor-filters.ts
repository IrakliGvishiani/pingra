import { Component, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MonitorState } from '../../core/api/models';

export const STATES: readonly MonitorState[] = ['Unknown', 'Up', 'Down'];

/** What the list shows. Everything lives in the address, so that it survives a reload and can be shared. */
export interface MonitorFilter {
  readonly state: MonitorState | null;
  readonly isPaused: boolean | null;
  readonly search: string;
}

/** Presentational. The search starts with Enter or the button. */
@Component({
  selector: 'app-monitor-filters',
  imports: [MatButton, MatFormFieldModule, MatInput, MatSelectModule],
  template: `
    <form role="search" (submit)="search($event, text.value)">
      <div class="inline">
        <mat-form-field subscriptSizing="dynamic">
          <mat-label>Search name or URL</mat-label>
          <input #text matInput type="search" maxlength="200" autocomplete="off" [value]="filter().search" />
        </mat-form-field>
        <mat-form-field subscriptSizing="dynamic">
          <mat-label>State</mat-label>
          <mat-select [value]="filter().state" (selectionChange)="changed.emit({ state: $event.value })">
            <mat-option [value]="null">All</mat-option>
            @for (state of states; track state) {
              <mat-option [value]="state">{{ state }}</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field subscriptSizing="dynamic">
          <mat-label>Paused</mat-label>
          <mat-select [value]="filter().isPaused" (selectionChange)="changed.emit({ isPaused: $event.value })">
            <mat-option [value]="null">All</mat-option>
            <mat-option [value]="true">Paused</mat-option>
            <mat-option [value]="false">Active</mat-option>
          </mat-select>
        </mat-form-field>
        <button matButton="outlined" type="submit">Search</button>
      </div>
    </form>
  `,
})
export class MonitorFilters {
  readonly filter = input.required<MonitorFilter>();
  readonly changed = output<Partial<MonitorFilter>>();

  protected readonly states = STATES;

  protected search(event: Event, text: string): void {
    event.preventDefault();
    this.changed.emit({ search: text.trim() });
  }
}
