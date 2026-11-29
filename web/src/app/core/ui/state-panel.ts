import { Component, computed, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatProgressSpinner } from '@angular/material/progress-spinner';
import { ApiError } from '../api/api-error';
import { errorMessage } from '../api/error-messages';
import { Icon } from './icon';

/** Loading, error with retry, or empty. Shows its content when none of them applies. */
@Component({
  selector: 'app-state-panel',
  imports: [MatButton, MatProgressSpinner, Icon],
  template: `
    @if (loading()) {
      <div class="panel" role="status">
        <mat-spinner diameter="36" aria-label="Loading" />
      </div>
    } @else if (message(); as text) {
      <div class="panel" role="alert">
        <app-icon name="alert" />
        <p>{{ text }}</p>
        <button matButton="outlined" type="button" (click)="retry.emit()">Try again</button>
      </div>
    } @else if (empty()) {
      <div class="panel" role="status">
        <p>{{ emptyText() }}</p>
      </div>
    } @else {
      <ng-content />
    }
  `,
  styles: `
    .panel {
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 0.75rem;
      padding: 2.5rem 1rem;
      color: var(--mat-sys-on-surface-variant);
      text-align: center;
    }
    p {
      margin: 0;
    }
  `,
})
export class StatePanel {
  readonly loading = input(false);
  readonly error = input<ApiError | null>(null);
  readonly empty = input(false);
  readonly emptyText = input('Nothing here yet.');
  readonly retry = output();

  protected readonly message = computed(() => {
    const error = this.error();
    return error && errorMessage(error);
  });
}
