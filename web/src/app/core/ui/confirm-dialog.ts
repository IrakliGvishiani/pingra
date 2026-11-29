import { Component, Injectable, computed, inject, signal } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule } from '@angular/material/dialog';
import { MatFormField, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { firstValueFrom } from 'rxjs';

export interface Confirmation {
  readonly title: string;
  readonly message: string;
  readonly action: string;
  /** When set, the user has to type this text before the action is enabled. */
  readonly typeToConfirm?: string;
}

@Component({
  imports: [MatDialogModule, MatButton, MatFormField, MatLabel, MatInput],
  template: `
    <h2 mat-dialog-title>{{ data.title }}</h2>
    <mat-dialog-content>
      <p>{{ data.message }}</p>
      @if (data.typeToConfirm; as expected) {
        <mat-form-field class="wide">
          <mat-label>Type “{{ expected }}” to confirm</mat-label>
          <input #text matInput autocomplete="off" (input)="typed.set(text.value)" />
        </mat-form-field>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button matButton type="button" [mat-dialog-close]="false">Cancel</button>
      <button matButton="filled" type="button" [mat-dialog-close]="true" [disabled]="!ready()">{{ data.action }}</button>
    </mat-dialog-actions>
  `,
})
export class ConfirmDialog {
  protected readonly data = inject<Confirmation>(MAT_DIALOG_DATA);
  protected readonly typed = signal('');
  protected readonly ready = computed(() => !this.data.typeToConfirm || this.typed() === this.data.typeToConfirm);
}

@Injectable({ providedIn: 'root' })
export class ConfirmService {
  private readonly dialogs = inject(MatDialog);

  async ask(confirmation: Confirmation): Promise<boolean> {
    const dialog = this.dialogs.open<ConfirmDialog, Confirmation, boolean>(ConfirmDialog, { data: confirmation, maxWidth: '32rem' });
    return (await firstValueFrom(dialog.afterClosed())) === true;
  }
}
