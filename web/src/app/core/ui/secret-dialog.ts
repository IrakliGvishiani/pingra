import { Component, Injectable, inject, signal } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule } from '@angular/material/dialog';
import { MatFormField, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { firstValueFrom } from 'rxjs';
import { CLIPBOARD } from '../platform/tokens';

export interface SecretDialogData {
  readonly name: string;
  readonly secret: string;
  /** Defaults describe the signing secret of a webhook. */
  readonly title?: string;
  readonly label?: string;
  readonly warning?: string;
}

/** The only place where a secret (signing secret, API key) is shown. It lives as long as the dialog and is kept nowhere else. */
@Component({
  imports: [MatDialogModule, MatButton, MatFormField, MatLabel, MatInput],
  template: `
    <h2 mat-dialog-title>{{ data.title ?? 'Signing secret of ' + data.name }}</h2>
    <mat-dialog-content>
      <p class="warning" role="alert">
        {{ data.warning ?? 'This secret is shown only once. Store it now in your receiver: Pingra cannot show it again, only replace it.' }}
      </p>
      <mat-form-field class="wide">
        <mat-label>{{ data.label ?? 'Signing secret' }}</mat-label>
        <input matInput readonly autocomplete="off" spellcheck="false" [value]="data.secret" />
      </mat-form-field>
      <p role="status">{{ message() }}</p>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button matButton type="button" (click)="copy()">Copy</button>
      <button matButton="filled" type="button" [mat-dialog-close]="true">I have stored it</button>
    </mat-dialog-actions>
  `,
  styles: `
    .warning {
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class SecretDialog {
  private readonly clipboard = inject(CLIPBOARD);
  protected readonly data = inject<SecretDialogData>(MAT_DIALOG_DATA);
  protected readonly message = signal('');

  protected async copy(): Promise<void> {
    const copied = await this.clipboard.write(this.data.secret);
    this.message.set(copied ? 'Copied.' : 'Copying is not possible here. Select the text and copy it yourself.');
  }
}

@Injectable({ providedIn: 'root' })
export class SecretDialogService {
  private readonly dialogs = inject(MatDialog);

  /** Cannot be closed by accident (Escape, a click next to it). */
  async show(data: SecretDialogData): Promise<void> {
    const dialog = this.dialogs.open(SecretDialog, { data, width: '32rem', disableClose: true });
    await firstValueFrom(dialog.afterClosed());
  }
}
