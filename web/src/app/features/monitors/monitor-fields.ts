import { Component, computed, input } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { PlanDto } from '../../core/api/models';
import { FormError } from '../../core/ui/form-error';
import { HeadersEditor } from './headers-editor';
import { formatInterval, intervalOptions } from './interval';
import { METHODS, MonitorForm } from './monitor-form';

/** Presentational: all fields of a monitor. */
@Component({
  selector: 'app-monitor-fields',
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatSelectModule, FormError, HeadersEditor],
  template: `
    <ng-container [formGroup]="form()">
      <mat-form-field>
        <mat-label>Name</mat-label>
        <input matInput formControlName="name" autocomplete="off" />
        <mat-error><app-form-error [control]="form().controls.name" /></mat-error>
      </mat-form-field>
      <div class="inline">
        <mat-form-field class="method">
          <mat-label>Method</mat-label>
          <mat-select formControlName="method">
            @for (method of methods; track method) {
              <mat-option [value]="method">{{ method }}</mat-option>
            }
          </mat-select>
          <mat-error><app-form-error [control]="form().controls.method" /></mat-error>
        </mat-form-field>
        <mat-form-field class="url">
          <mat-label>URL</mat-label>
          <input matInput formControlName="url" inputmode="url" autocomplete="off" />
          <mat-hint>A complete HTTP or HTTPS address.</mat-hint>
          <mat-error><app-form-error [control]="form().controls.url" /></mat-error>
        </mat-form-field>
      </div>
      @if (form().controls.method.value === 'POST') {
        <p class="notice" id="body-notice">
          The body is stored as plain text and is visible to every member of the organization. Put secrets in a secret header.
        </p>
        <mat-form-field>
          <mat-label>Body</mat-label>
          <textarea matInput formControlName="body" rows="5" aria-describedby="body-notice"></textarea>
          <mat-error><app-form-error [control]="form().controls.body" /></mat-error>
        </mat-form-field>
      }
      <div class="inline">
        <mat-form-field>
          <mat-label>Interval</mat-label>
          <mat-select formControlName="intervalSeconds">
            @for (option of intervals(); track option.seconds) {
              <mat-option [value]="option.seconds">{{ option.label }}</mat-option>
            }
          </mat-select>
          <mat-hint>{{ planHint() }}</mat-hint>
          <mat-error><app-form-error [control]="form().controls.intervalSeconds" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>Timeout in seconds</mat-label>
          <input matInput type="number" min="1" max="60" formControlName="timeoutSeconds" />
          <mat-error><app-form-error [control]="form().controls.timeoutSeconds" /></mat-error>
        </mat-form-field>
      </div>

      <h2>Expectations</h2>
      <mat-form-field>
        <mat-label>Expected status</mat-label>
        <input matInput formControlName="expectedStatus" autocomplete="off" />
        <mat-hint>Codes or ranges, for example 200-299,301.</mat-hint>
        <mat-error><app-form-error [control]="form().controls.expectedStatus" /></mat-error>
      </mat-form-field>
      <div class="inline">
        <mat-form-field>
          <mat-label>Maximum response time in ms</mat-label>
          <input matInput type="number" min="100" max="60000" formControlName="maxResponseMs" />
          <mat-hint>Optional.</mat-hint>
          <mat-error><app-form-error [control]="form().controls.maxResponseMs" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>Response contains</mat-label>
          <input matInput formControlName="bodyContains" autocomplete="off" />
          <mat-hint>Optional.</mat-hint>
          <mat-error><app-form-error [control]="form().controls.bodyContains" /></mat-error>
        </mat-form-field>
      </div>

      <app-headers-editor [rows]="form().controls.headers" />

      <h2>Advanced</h2>
      <div class="inline">
        <mat-form-field>
          <mat-label>Failures until down</mat-label>
          <input matInput type="number" min="1" max="10" formControlName="failureThreshold" />
          <mat-error><app-form-error [control]="form().controls.failureThreshold" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>Successes until up</mat-label>
          <input matInput type="number" min="1" max="10" formControlName="recoveryThreshold" />
          <mat-error><app-form-error [control]="form().controls.recoveryThreshold" /></mat-error>
        </mat-form-field>
      </div>
    </ng-container>
  `,
  styles: `
    :host {
      display: flex;
      flex-direction: column;
      gap: 0.5rem;
    }
    .notice {
      margin: 0;
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-secondary-container);
      color: var(--mat-sys-on-secondary-container);
    }
    .inline .method {
      flex: 0 0 8rem;
    }
  `,
})
export class MonitorFields {
  readonly form = input.required<MonitorForm>();
  readonly plan = input.required<PlanDto>();
  /** The interval that is already stored. */
  readonly storedInterval = input<number | null>(null);

  protected readonly methods = METHODS;
  protected readonly intervals = computed(() =>
    intervalOptions(this.plan().minIntervalSeconds, this.storedInterval()).map((seconds) => ({
      seconds,
      label: formatInterval(seconds),
    })),
  );
  protected readonly planHint = computed(
    () => `The ${this.plan().name} plan allows ${formatInterval(this.plan().minIntervalSeconds)} or longer.`,
  );
}
