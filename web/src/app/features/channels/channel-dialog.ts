import { Component, Injectable, inject } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { Observable, firstValueFrom, map } from 'rxjs';
import { ApiError } from '../../core/api/api-error';
import { ChannelApi } from '../../core/api/channel-api';
import { ChannelDto, ChannelSecretDto } from '../../core/api/models';
import { FormError } from '../../core/ui/form-error';
import { Submission } from '../../core/ui/submission';
import { SCOPES, TYPES, channelChanges, createChannelForm, toChannelInput } from './channel-form';

export interface ChannelDialogData {
  readonly organizationId: string;
  /** Null for a new one. */
  readonly channel: ChannelDto | null;
  readonly monitors: readonly { id: string; name: string }[];
}

/** What came of it: the saved channel, or a failure that concerns the whole page. Null when it was cancelled. */
export type ChannelDialogResult = { readonly saved: ChannelSecretDto } | { readonly refused: ApiError } | null;

@Component({
  imports: [ReactiveFormsModule, MatButton, MatDialogModule, MatFormFieldModule, MatInput, MatSelectModule, FormError],
  template: `
    <h2 mat-dialog-title>{{ data.channel ? 'Edit channel' : 'New channel' }}</h2>
    <form [formGroup]="form" (ngSubmit)="save()" novalidate>
      <mat-dialog-content>
        @if (!data.channel) {
          <mat-form-field class="wide">
            <mat-label>Type</mat-label>
            <mat-select formControlName="type">
              @for (type of types; track type) {
                <mat-option [value]="type">{{ type }}</mat-option>
              }
            </mat-select>
          </mat-form-field>
        }
        <mat-form-field class="wide">
          <mat-label>Name</mat-label>
          <input matInput formControlName="name" autocomplete="off" />
          <mat-error><app-form-error [control]="form.controls.name" /></mat-error>
        </mat-form-field>
        <mat-form-field class="wide">
          <mat-label>{{ form.controls.type.value === 'Email' ? 'Address of a member' : 'URL' }}</mat-label>
          <input matInput formControlName="target" autocomplete="off" spellcheck="false" />
          <mat-hint>
            @if (form.controls.type.value === 'Email') {
              Only confirmed members of this organization.
            } @else if (data.channel) {
              Leave empty to keep {{ data.channel.target }}. A stored URL is never shown again.
            } @else {
              Use HTTPS. The URL is stored encrypted and never shown again.
            }
          </mat-hint>
          <mat-error><app-form-error [control]="form.controls.target" /></mat-error>
        </mat-form-field>
        <mat-form-field class="wide">
          <mat-label>Tell about</mat-label>
          <mat-select formControlName="scope">
            @for (scope of scopes; track scope.value) {
              <mat-option [value]="scope.value">{{ scope.label }}</mat-option>
            }
          </mat-select>
          <mat-error><app-form-error [control]="form.controls.scope" /></mat-error>
        </mat-form-field>
        @if (form.controls.scope.value === 'Selected') {
          <mat-form-field class="wide">
            <mat-label>Monitors</mat-label>
            <mat-select formControlName="monitorIds" multiple>
              @for (monitor of data.monitors; track monitor.id) {
                <mat-option [value]="monitor.id">{{ monitor.name }}</mat-option>
              }
            </mat-select>
            <mat-error><app-form-error [control]="form.controls.monitorIds" /></mat-error>
          </mat-form-field>
        }
        <app-form-error [error]="submission.error()" />
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button matButton type="button" [mat-dialog-close]="null">Cancel</button>
        <button matButton="filled" type="submit" [disabled]="submission.busy()">Save</button>
      </mat-dialog-actions>
    </form>
  `,
  styles: `
    mat-form-field {
      margin-bottom: 0.75rem;
    }
  `,
})
export class ChannelDialog {
  private readonly api = inject(ChannelApi);
  private readonly dialog = inject<MatDialogRef<ChannelDialog, ChannelDialogResult>>(MatDialogRef);
  protected readonly data = inject<ChannelDialogData>(MAT_DIALOG_DATA);
  protected readonly types = TYPES;
  protected readonly scopes = SCOPES;
  protected readonly form = createChannelForm(this.data.channel);
  protected readonly submission = new Submission(this.form, (error) => this.refused(error));

  protected async save(): Promise<void> {
    const result = await this.submission.run(() => this.request());
    if (result) {
      this.dialog.close({ saved: result.value });
    }
  }

  private request(): Observable<ChannelSecretDto> {
    const { organizationId, channel } = this.data;
    const input = toChannelInput(this.form);
    return channel === null
      ? this.api.create(organizationId, input)
      : this.api
          .update(organizationId, channel.id, channelChanges(channel, input))
          .pipe(map((updated) => ({ channel: updated, signingSecret: null })));
  }

  /** A reached limit is shown here. Everything else that is not about the fields concerns the page. */
  private refused(error: ApiError): void {
    if ((error.status === 403 && error.code !== 'plan_limit_reached') || error.status === 404 || error.status === 401) {
      this.dialog.close({ refused: error });
    }
  }
}

@Injectable({ providedIn: 'root' })
export class ChannelDialogService {
  private readonly dialogs = inject(MatDialog);

  async edit(data: ChannelDialogData): Promise<ChannelDialogResult> {
    const dialog = this.dialogs.open<ChannelDialog, ChannelDialogData, ChannelDialogResult>(ChannelDialog, { data, width: '32rem' });
    return (await firstValueFrom(dialog.afterClosed())) ?? null;
  }
}
