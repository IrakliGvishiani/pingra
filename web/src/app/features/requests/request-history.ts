import { DatePipe } from '@angular/common';
import { Component, input, output } from '@angular/core';
import { MatButton, MatIconButton } from '@angular/material/button';
import { ApiError } from '../../core/api/api-error';
import { RequestRunListItem } from '../../core/api/request-models';
import { Icon } from '../../core/ui/icon';
import { StatePanel } from '../../core/ui/state-panel';

/**
 * The history of the organization, newest first. Everyone who may run requests sees all of it; a Member deletes only their own runs,
 * Owners and Admins any run and the whole history (docs/role-matrix.md). The server checks it again.
 */
@Component({
  selector: 'app-request-history',
  imports: [DatePipe, MatButton, MatIconButton, Icon, StatePanel],
  template: `
    <aside aria-labelledby="history-title">
      <div class="head">
        <h2 id="history-title">History</h2>
        @if (manageAll() && runs().length > 0) {
          <button matButton type="button" [disabled]="busy()" (click)="clear.emit()">Clear history</button>
        }
      </div>
      <app-state-panel [loading]="loading()" [error]="error()" [empty]="runs().length === 0" emptyText="No requests yet." (retry)="retry.emit()">
        <ul class="runs">
          @for (run of runs(); track run.id) {
            <li data-run>
              <button type="button" class="load" [attr.aria-label]="'Load ' + run.method + ' ' + run.url" (click)="load.emit(run)">
                <span data-summary class="summary">
                  <span class="method">{{ run.method }}</span>
                  <span class="url">{{ run.url }}</span>
                  <span class="outcome" [class.bad]="run.errorCode !== null || (run.statusCode ?? 0) >= 400">{{ run.statusCode ?? run.errorCode }}</span>
                  <span class="duration">{{ run.durationMs }} ms</span>
                </span>
                <span class="when">{{ run.ranAt | date: 'short' }}</span>
              </button>
              @if (manageAll() || run.userId === userId()) {
                <button
                  matIconButton
                  type="button"
                  data-delete
                  [disabled]="busy()"
                  [attr.aria-label]="'Delete run ' + run.method + ' ' + run.url"
                  (click)="remove.emit(run)"
                >
                  <app-icon name="close" />
                </button>
              }
            </li>
          }
        </ul>
      </app-state-panel>
    </aside>
  `,
  styles: `
    .head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 0.5rem;
    }
    h2 {
      margin: 0;
      font: var(--mat-sys-title-medium);
    }
    .runs {
      margin: 0.5rem 0 0;
      padding: 0;
      list-style: none;
    }
    li {
      display: flex;
      align-items: center;
      gap: 0.25rem;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
    }
    .load {
      flex: 1 1 auto;
      min-width: 0;
      padding: 0.5rem 0.25rem;
      border: 0;
      border-radius: 0.25rem;
      background: none;
      color: inherit;
      font: var(--mat-sys-body-medium);
      text-align: left;
      cursor: pointer;
    }
    .load:hover {
      background: var(--mat-sys-surface-container-high);
    }
    .load:focus-visible {
      outline: 2px solid var(--mat-sys-primary);
      outline-offset: 1px;
    }
    .summary {
      display: flex;
      flex-wrap: wrap;
      gap: 0 0.5rem;
    }
    .method {
      font-weight: 600;
    }
    .url {
      flex: 1 1 100%;
      overflow-wrap: anywhere;
    }
    .outcome.bad {
      color: var(--mat-sys-error);
    }
    .duration,
    .when {
      color: var(--mat-sys-on-surface-variant);
      font: var(--mat-sys-body-small);
    }
  `,
})
export class RequestHistory {
  readonly runs = input.required<readonly RequestRunListItem[]>();
  readonly loading = input(false);
  readonly error = input<ApiError | null>(null);
  readonly busy = input(false);
  /** The signed-in user: a Member may delete these runs. */
  readonly userId = input<string | null>(null);
  /** Owners and Admins: every run, and clearing. */
  readonly manageAll = input(false);

  readonly load = output<RequestRunListItem>();
  readonly remove = output<RequestRunListItem>();
  readonly clear = output();
  readonly retry = output();
}
