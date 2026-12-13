import { Component, computed, input, output } from '@angular/core';
import { MatFormField, MatHint, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatTab, MatTabGroup } from '@angular/material/tabs';
import { AuthType, BodyType, REQUEST_METHODS, RequestMethod } from '../../core/api/request-models';
import { PairEditor } from './pair-editor';
import { RequestDraft } from './request-draft';

const BODY_METHODS: readonly RequestMethod[] = ['POST', 'PUT', 'PATCH', 'DELETE'];

/** Method, URL and the tabs of a request. Presentational: every change is a new draft. */
@Component({
  selector: 'app-request-editor',
  imports: [MatFormField, MatHint, MatLabel, MatInput, MatTab, MatTabGroup, PairEditor],
  template: `
    <div class="line">
      <mat-form-field class="method" subscriptSizing="dynamic">
        <mat-label>Method</mat-label>
        <select #method matNativeControl data-method (change)="patch({ method: $any(method.value) })">
          @for (name of methods; track name) {
            <option [value]="name" [selected]="name === draft().method">{{ name }}</option>
          }
        </select>
      </mat-form-field>
      <mat-form-field class="url" subscriptSizing="dynamic">
        <mat-label>URL (http or https)</mat-label>
        <input
          #url
          matInput
          data-url
          type="url"
          autocomplete="off"
          spellcheck="false"
          [value]="draft().url"
          (input)="patch({ url: url.value })"
        />
      </mat-form-field>
    </div>

    <mat-tab-group animationDuration="0ms" mat-stretch-tabs="false">
      <mat-tab label="Params">
        <app-pair-editor kind="query" noun="param" [pairs]="draft().query" (changed)="patch({ query: $event })" />
      </mat-tab>
      <mat-tab label="Headers">
        <p class="hint">Mark a header as secret when its name does not say so: its value is then not stored in the history.</p>
        <app-pair-editor kind="headers" noun="header" [secrets]="true" [pairs]="draft().headers" (changed)="patch({ headers: $event })" />
      </mat-tab>
      <mat-tab label="Body">
        <mat-form-field subscriptSizing="dynamic">
          <mat-label>Body type</mat-label>
          <select #bodyType matNativeControl data-body-type (change)="patch({ bodyType: $any(bodyType.value) })">
            @for (type of bodyTypes; track type.value) {
              <option [value]="type.value" [selected]="type.value === draft().bodyType">{{ type.label }}</option>
            }
          </select>
        </mat-form-field>
        @if (bodyIgnored()) {
          <p class="hint" role="status">Only POST, PUT, PATCH and DELETE requests have a body.</p>
        }
        @switch (draft().bodyType) {
          @case ('form') {
            <app-pair-editor kind="form" noun="field" [pairs]="draft().form" (changed)="patch({ form: $event, bodyNote: null })" />
          }
          @case ('none') {}
          @default {
            <mat-form-field class="wide">
              <mat-label>{{ draft().bodyType === 'json' ? 'JSON' : 'Text' }}</mat-label>
              <textarea
                #content
                matInput
                data-content
                rows="10"
                spellcheck="false"
                [value]="draft().content"
                (input)="patch({ content: content.value, bodyNote: null })"
              ></textarea>
              @if (draft().bodyType === 'json') {
                <mat-hint>Must be valid JSON. Content-Type is set from the type unless a header sets it.</mat-hint>
              }
            </mat-form-field>
          }
        }
        @if (draft().bodyNote === 'redacted') {
          <p class="hint">Secret values of this body were not stored in the history and show as ***. Replace them before sending.</p>
        } @else if (draft().bodyNote === 'omitted') {
          <p class="hint">This body was not stored in the history (too large, or not valid JSON). Enter it again.</p>
        }
      </mat-tab>
      <mat-tab label="Auth">
        <mat-form-field subscriptSizing="dynamic">
          <mat-label>Auth type</mat-label>
          <select #authType matNativeControl data-auth-type (change)="patch({ authType: $any(authType.value) })">
            @for (type of authTypes; track type.value) {
              <option [value]="type.value" [selected]="type.value === draft().authType">{{ type.label }}</option>
            }
          </select>
        </mat-form-field>
        @switch (draft().authType) {
          @case ('bearer') {
            <mat-form-field class="wide">
              <mat-label>Token</mat-label>
              <input #token matInput data-token type="password" autocomplete="off" [value]="draft().token" (input)="patch({ token: token.value })" />
            </mat-form-field>
          }
          @case ('basic') {
            <div class="line">
              <mat-form-field>
                <mat-label>User name</mat-label>
                <input #username matInput data-username autocomplete="off" [value]="draft().username" (input)="patch({ username: username.value })" />
              </mat-form-field>
              <mat-form-field>
                <mat-label>Password</mat-label>
                <input
                  #password
                  matInput
                  data-password
                  type="password"
                  autocomplete="off"
                  [value]="draft().password"
                  (input)="patch({ password: password.value })"
                />
              </mat-form-field>
            </div>
          }
        }
        @if (draft().authType !== 'none') {
          <p class="hint">Sent as an Authorization header, which is a secret: its value is not stored in the history.</p>
        }
      </mat-tab>
    </mat-tab-group>
  `,
  styles: `
    .line {
      display: flex;
      flex-wrap: wrap;
      gap: 0.75rem;
    }
    .method {
      flex: 0 0 9rem;
    }
    .url,
    .line mat-form-field:not(.method) {
      flex: 1 1 16rem;
    }
    .wide {
      width: 100%;
    }
    mat-tab-group {
      margin-top: 0.75rem;
    }
    .hint {
      color: var(--mat-sys-on-surface-variant);
      font: var(--mat-sys-body-medium);
    }
    textarea {
      font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
    }
  `,
})
export class RequestEditor {
  readonly draft = input.required<RequestDraft>();
  readonly changed = output<RequestDraft>();

  protected readonly methods = REQUEST_METHODS;
  protected readonly bodyTypes: readonly { value: BodyType; label: string }[] = [
    { value: 'none', label: 'None' },
    { value: 'json', label: 'JSON' },
    { value: 'text', label: 'Text' },
    { value: 'form', label: 'Form (URL-encoded)' },
  ];
  protected readonly authTypes: readonly { value: AuthType; label: string }[] = [
    { value: 'none', label: 'None' },
    { value: 'bearer', label: 'Bearer token' },
    { value: 'basic', label: 'Basic (user name and password)' },
  ];
  protected readonly bodyIgnored = computed(() => this.draft().bodyType !== 'none' && !BODY_METHODS.includes(this.draft().method));

  protected patch(change: Partial<RequestDraft>): void {
    this.changed.emit({ ...this.draft(), ...change });
  }
}
