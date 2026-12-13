import { Component, Injectable, computed, inject, signal } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatCheckbox } from '@angular/material/checkbox';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule } from '@angular/material/dialog';
import { MatFormField, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { firstValueFrom } from 'rxjs';
import { formatInterval, intervalOptions } from '../monitors/interval';
import { SECRET_PLACEHOLDER, toCurl } from './curl';
import { MonitorPreview } from './monitor-preview';
import { RequestDraft } from './request-draft';

export interface CurlChoice {
  readonly draft: RequestDraft;
  readonly secrets: readonly string[];
}

/** Asks whether the secret values go into the copied command. Unchecked by default; the preview never shows them. */
@Component({
  imports: [MatDialogModule, MatButton, MatCheckbox],
  template: `
    <h2 mat-dialog-title>Copy as curl</h2>
    <mat-dialog-content>
      <p>This request has secret values: {{ data.secrets.join(', ') }}. They are copied as {{ placeholder }} unless you include them.</p>
      <pre data-curl>{{ preview }}</pre>
      <mat-checkbox data-include-secrets [checked]="include()" (change)="include.set($event.checked)">
        Include the secret values. Anyone who sees the copied text can use them.
      </mat-checkbox>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button matButton type="button" [mat-dialog-close]="undefined">Cancel</button>
      <button matButton="filled" type="button" [mat-dialog-close]="include()">Copy</button>
    </mat-dialog-actions>
  `,
  styles: `
    pre {
      max-height: 16rem;
      padding: 0.75rem;
      overflow: auto;
      border-radius: 0.5rem;
      background: var(--mat-sys-surface-container);
      white-space: pre-wrap;
      overflow-wrap: anywhere;
    }
  `,
})
export class CurlDialog {
  protected readonly data = inject<CurlChoice>(MAT_DIALOG_DATA);
  protected readonly include = signal(false);
  protected readonly preview = toCurl(this.data.draft, false);
  protected readonly placeholder = SECRET_PLACEHOLDER;
}

export interface MonitorChoice {
  readonly preview: MonitorPreview;
  readonly minIntervalSeconds: number;
}

export interface MonitorSettings {
  readonly name: string;
  readonly intervalSeconds: number;
}

/** Says what the monitor will get and what it will not, before anything is created. */
@Component({
  imports: [MatDialogModule, MatButton, MatFormField, MatLabel, MatInput],
  template: `
    <h2 mat-dialog-title>Create monitor from this request</h2>
    <mat-dialog-content>
      @if (data.preview.unsupported; as reason) {
        <p role="alert">{{ reason }}</p>
      } @else {
        <mat-form-field class="wide">
          <mat-label>Name</mat-label>
          <input #nameInput matInput data-monitor-name maxlength="100" [value]="name()" (input)="name.set(nameInput.value)" />
        </mat-form-field>
        <mat-form-field class="wide">
          <mat-label>Interval</mat-label>
          <select #interval matNativeControl data-interval (change)="intervalSeconds.set(+interval.value)">
            @for (seconds of intervals; track seconds) {
              <option [value]="seconds" [selected]="seconds === intervalSeconds()">{{ format(seconds) }}</option>
            }
          </select>
        </mat-form-field>
        <h3>Converted</h3>
        <ul data-converted>
          @for (part of data.preview.converted; track $index) {
            <li>{{ part }}</li>
          }
        </ul>
        @if (data.preview.notConverted.length > 0) {
          <h3>Not converted</h3>
          <ul data-not-converted>
            @for (part of data.preview.notConverted; track $index) {
              <li><code>{{ part.part }}</code> {{ part.reason }}</li>
            }
          </ul>
        }
        <p class="note">
          Redirects, timings and the answer are not part of a monitor. The monitor sends its own checks, with its own timeout and
          assertions, and its address is checked again on every check.
        </p>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button matButton type="button" [mat-dialog-close]="undefined">Cancel</button>
      <button matButton="filled" type="button" [disabled]="!ready()" [mat-dialog-close]="settings()">Create monitor</button>
    </mat-dialog-actions>
  `,
  styles: `
    .wide {
      width: 100%;
    }
    h3 {
      margin: 0.5rem 0 0.25rem;
      font: var(--mat-sys-title-small);
    }
    ul {
      margin: 0;
      padding-left: 1.25rem;
      overflow-wrap: anywhere;
    }
    .note {
      color: var(--mat-sys-on-surface-variant);
    }
  `,
})
export class MonitorDialog {
  protected readonly data = inject<MonitorChoice>(MAT_DIALOG_DATA);
  protected readonly intervals = intervalOptions(this.data.minIntervalSeconds, null);
  protected readonly name = signal(this.data.preview.name.slice(0, 100));
  protected readonly intervalSeconds = signal(Math.max(300, this.data.minIntervalSeconds));
  protected readonly ready = computed(() => this.data.preview.supported && this.name().trim() !== '');
  protected readonly settings = computed<MonitorSettings>(() => ({ name: this.name().trim(), intervalSeconds: this.intervalSeconds() }));
  protected readonly format = formatInterval;
}

/** Opens the dialogs of the page; the page decides what happens with the answer. */
@Injectable({ providedIn: 'root' })
export class RequestDialogs {
  private readonly dialogs = inject(MatDialog);

  /** True with the secrets, false without them, undefined when cancelled. */
  async curl(choice: CurlChoice): Promise<boolean | undefined> {
    const ref = this.dialogs.open<CurlDialog, CurlChoice, boolean>(CurlDialog, { data: choice, maxWidth: '40rem' });
    return firstValueFrom(ref.afterClosed());
  }

  async monitor(choice: MonitorChoice): Promise<MonitorSettings | undefined> {
    const ref = this.dialogs.open<MonitorDialog, MonitorChoice, MonitorSettings>(MonitorDialog, { data: choice, maxWidth: '40rem' });
    return firstValueFrom(ref.afterClosed());
  }
}
