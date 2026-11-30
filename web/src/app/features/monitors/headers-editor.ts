import { Component, input } from '@angular/core';
import { FormArray, ReactiveFormsModule } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatCheckbox } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { FormError } from '../../core/ui/form-error';
import { HeaderRow, MAX_HEADERS } from './monitor-form';

/** Presentational: rows of request headers. The stored value of a secret header is never here, it can only be kept. */
@Component({
  selector: 'app-headers-editor',
  imports: [ReactiveFormsModule, MatButton, MatCheckbox, MatFormFieldModule, MatInput, FormError],
  template: `
    <fieldset>
      <legend>Headers</legend>
      @for (row of rows().controls; track row; let i = $index) {
        <div class="inline" [formGroup]="row">
          <mat-form-field>
            <mat-label>Header name</mat-label>
            <input matInput formControlName="name" autocomplete="off" />
            <mat-error><app-form-error [control]="row.controls.name" /></mat-error>
          </mat-form-field>
          <mat-form-field>
            <mat-label>Value</mat-label>
            <input
              matInput
              formControlName="value"
              [type]="row.controls.isSecret.value ? 'password' : 'text'"
              [autocomplete]="row.controls.isSecret.value ? 'new-password' : 'off'"
            />
            @if (row.canKeep()) {
              <mat-hint>•••••• stored, leave empty to keep</mat-hint>
            } @else if (row.mustReenter()) {
              <mat-hint>The address leads to another server. Enter the value again.</mat-hint>
            }
            <mat-error><app-form-error [control]="row.controls.value" /></mat-error>
          </mat-form-field>
          <mat-checkbox formControlName="isSecret">Secret</mat-checkbox>
          <button matButton type="button" [attr.aria-label]="'Remove header ' + (i + 1)" (click)="remove(i)">Remove</button>
        </div>
      }
      @if (rows().invalid && rows().hasError('api')) {
        <p role="alert"><app-form-error [control]="rows()" /></p>
      }
      <button matButton="outlined" type="button" [disabled]="rows().length >= max" (click)="add()">Add header</button>
    </fieldset>
  `,
  styles: `
    fieldset {
      margin: 0 0 1rem;
      padding: 0;
      border: 0;
    }
    legend {
      margin-bottom: 0.5rem;
      font: var(--mat-sys-title-medium);
    }
  `,
})
export class HeadersEditor {
  readonly rows = input.required<FormArray<HeaderRow>>();

  protected readonly max = MAX_HEADERS;

  protected add(): void {
    this.rows().push(new HeaderRow());
  }

  protected remove(index: number): void {
    this.rows().removeAt(index);
  }
}
