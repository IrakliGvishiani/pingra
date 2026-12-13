import { Component, input, output } from '@angular/core';
import { MatButton, MatIconButton } from '@angular/material/button';
import { MatCheckbox } from '@angular/material/checkbox';
import { MatFormField, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { Icon } from '../../core/ui/icon';
import { Pair, newPair } from './request-draft';

/** Rows of names and values: params, headers or form fields. Presentational: every change is a new list. */
@Component({
  selector: 'app-pair-editor',
  imports: [MatButton, MatIconButton, MatCheckbox, MatFormField, MatLabel, MatInput, Icon],
  template: `
    <ul class="pairs" [attr.data-pairs]="kind()">
      @for (pair of pairs(); track pair.id; let i = $index) {
        <li data-pair>
          <mat-form-field subscriptSizing="dynamic">
            <mat-label>Name</mat-label>
            <input #name matInput data-name autocomplete="off" spellcheck="false" [value]="pair.name" (input)="update(i, { name: name.value })" />
          </mat-form-field>
          <mat-form-field subscriptSizing="dynamic">
            <mat-label>Value</mat-label>
            <input
              #value
              matInput
              data-value
              autocomplete="off"
              spellcheck="false"
              [type]="pair.secret ? 'password' : 'text'"
              [value]="pair.value"
              [placeholder]="pair.missing ? 'Not stored in the history: enter it again' : ''"
              [attr.aria-invalid]="pair.missing && pair.value === '' ? true : null"
              (input)="update(i, { value: value.value })"
            />
          </mat-form-field>
          @if (secrets()) {
            <mat-checkbox data-secret [checked]="pair.secret" (change)="update(i, { secret: $event.checked })">Secret</mat-checkbox>
          }
          <button matIconButton type="button" [attr.aria-label]="'Remove ' + noun() + ' ' + (i + 1)" (click)="remove(i)">
            <app-icon name="close" />
          </button>
        </li>
      }
    </ul>
    <button matButton type="button" (click)="add()">Add {{ noun() }}</button>
  `,
  styles: `
    .pairs {
      margin: 0;
      padding: 0;
      list-style: none;
    }
    li {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.5rem;
      margin-bottom: 0.5rem;
    }
    mat-form-field {
      flex: 1 1 12rem;
    }
  `,
})
export class PairEditor {
  readonly pairs = input.required<readonly Pair[]>();
  /** query, headers or form: the data attribute of the list. */
  readonly kind = input.required<string>();
  readonly noun = input.required<string>();
  /** Headers can be marked as secret. */
  readonly secrets = input(false);
  readonly changed = output<readonly Pair[]>();

  protected update(index: number, change: Partial<Pair>): void {
    this.changed.emit(this.pairs().map((pair, i) => (i === index ? { ...pair, ...change } : pair)));
  }

  protected add(): void {
    this.changed.emit([...this.pairs(), newPair()]);
  }

  protected remove(index: number): void {
    this.changed.emit(this.pairs().filter((_, i) => i !== index));
  }
}
