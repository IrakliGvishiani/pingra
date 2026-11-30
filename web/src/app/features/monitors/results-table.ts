import { DatePipe } from '@angular/common';
import { Component, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { CheckResultDto } from '../../core/api/models';

/** Presentational: one page of results. Times are local, the tooltip has UTC. */
@Component({
  selector: 'app-results-table',
  imports: [DatePipe, MatButton],
  template: `
    <div class="scroll">
      <table>
        <caption class="cdk-visually-hidden">Recent checks</caption>
        <thead>
          <tr>
            <th scope="col">Time</th>
            <th scope="col">Result</th>
            <th scope="col">Status</th>
            <th scope="col">Time taken</th>
            <th scope="col">Error</th>
          </tr>
        </thead>
        <tbody>
          @for (result of results(); track result.id) {
            <tr>
              <td>
                <time [attr.datetime]="result.checkedAt" [title]="(result.checkedAt | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC') + ' UTC'">
                  {{ result.checkedAt | date: 'medium' }}
                </time>
              </td>
              <td><span class="tag" [class.failed]="!result.success">{{ result.success ? 'OK' : 'Failed' }}</span></td>
              <td>{{ result.statusCode ?? '–' }}</td>
              <td>{{ result.responseMs === null ? '–' : result.responseMs + ' ms' }}</td>
              <td [title]="result.errorMessage ?? ''">{{ result.errorType ?? '' }}</td>
            </tr>
          }
        </tbody>
      </table>
    </div>
    @if (pages() > 1) {
      <nav class="inline" aria-label="Pages of results">
        <button matButton type="button" [disabled]="page() <= 1" (click)="go.emit(page() - 1)">Newer</button>
        <span>Page {{ page() }} of {{ pages() }}</span>
        <button matButton type="button" [disabled]="page() >= pages()" (click)="go.emit(page() + 1)">Older</button>
      </nav>
    }
  `,
  styles: `
    .scroll {
      overflow-x: auto;
    }
    table {
      width: 100%;
      border-collapse: collapse;
    }
    th,
    td {
      padding: 0.5rem 0.75rem 0.5rem 0;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
      text-align: left;
      white-space: nowrap;
    }
    .failed {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class ResultsTable {
  readonly results = input.required<readonly CheckResultDto[]>();
  readonly page = input.required<number>();
  readonly pages = input.required<number>();
  readonly go = output<number>();
}
