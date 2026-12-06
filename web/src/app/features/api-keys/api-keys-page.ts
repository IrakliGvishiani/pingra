import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { firstValueFrom } from 'rxjs';
import { ApiError } from '../../core/api/api-error';
import { ApiKeyApi } from '../../core/api/api-key-api';
import { ApiKeyDto } from '../../core/api/models';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { can } from '../../core/organizations/permissions';
import { CLOCK } from '../../core/platform/tokens';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Loadable } from '../../core/ui/loadable';
import { SecretDialogService } from '../../core/ui/secret-dialog';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';
import { ApiKeyForm, ApiKeyRequest } from './api-key-form';

const DAY_MS = 24 * 60 * 60 * 1000;

type KeyState = 'Active' | 'Expired' | 'Revoked';

/** Keys of the organization for programs (docs/api.md). Owners and Admins only; the key is shown once, in a dialog. */
@Component({
  imports: [DatePipe, MatButton, StatePanel, ApiKeyForm],
  template: `
    <h1>API keys</h1>
    <p class="lead">Programs use a key to manage monitors and read results and incidents. A key acts for the organization, with only its scopes.</p>
    @if (!allowed()) {
      <p role="status">Only Owners and Admins can manage API keys.</p>
    } @else {
      <app-api-key-form [busy]="creation.busy()" [error]="creation.error()" (requested)="create($event)" />

      <app-state-panel
        [loading]="keys.loading()"
        [error]="keys.error()"
        [empty]="keys.value()?.length === 0"
        emptyText="No API key yet."
        (retry)="load()"
      >
        <ul class="rows">
          @for (key of keys.value(); track key.id) {
            <li data-key>
              <div class="main">
                <strong>{{ key.name }}</strong> <code>{{ key.prefix }}</code>
                <div class="sub">
                  @for (scope of key.scopes; track scope) {
                    <span class="tag">{{ scope }}</span>
                  }
                </div>
                <div class="sub">
                  {{ key.lastUsedAt ? 'Last used ' + (key.lastUsedAt | date: 'mediumDate') : 'Never used' }} ·
                  {{ key.expiresAt ? 'Expires ' + (key.expiresAt | date: 'mediumDate') : 'No expiry' }}
                </div>
              </div>
              @if (state(key); as current) {
                @if (current !== 'Active') {
                  <span class="tag">{{ current }}</span>
                }
                @if (current !== 'Revoked') {
                  <button matButton type="button" [disabled]="busy()" [attr.aria-label]="'Revoke ' + key.name" (click)="revoke(key)">
                    Revoke
                  </button>
                }
              }
            </li>
          }
        </ul>
      </app-state-panel>
    }
  `,
  styles: `
    .lead {
      color: var(--mat-sys-on-surface-variant);
    }
    .tag {
      margin-right: 0.25rem;
    }
  `,
})
export class ApiKeysPage {
  private readonly api = inject(ApiKeyApi);
  private readonly clock = inject(CLOCK);
  private readonly confirm = inject(ConfirmService);
  private readonly secrets = inject(SecretDialogService);
  private readonly toast = inject(ToastService);
  private readonly errors = inject(OrganizationErrors);
  private readonly current = inject(CurrentOrganization);
  private readonly form = viewChild(ApiKeyForm);

  protected readonly keys = new Loadable<readonly ApiKeyDto[]>();
  protected readonly creation = new Submission(null, (error) => this.refused(error));
  protected readonly busy = signal(false);
  protected readonly allowed = computed(() => can(this.current.role(), 'manage-api-keys'));
  protected readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    effect(() => {
      if (this.organizationId() !== null && this.allowed()) {
        untracked(() => void this.load());
      }
    });
  }

  protected state(key: ApiKeyDto): KeyState {
    if (key.revokedAt !== null) {
      return 'Revoked';
    }
    return key.expiresAt !== null && Date.parse(key.expiresAt) <= this.clock.now().getTime() ? 'Expired' : 'Active';
  }

  protected async load(keep = false): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      const error = await this.keys.load(this.api.list(id), keep);
      if (error && (error.status === 403 || error.status === 404)) {
        await this.errors.handle(error);
      }
    }
  }

  protected async create(request: ApiKeyRequest): Promise<void> {
    const id = this.organizationId();
    if (id === null) {
      return;
    }

    const expiresAt =
      request.expiresInDays === null ? null : new Date(this.clock.now().getTime() + request.expiresInDays * DAY_MS).toISOString();
    const result = await this.creation.run(() => this.api.create(id, { name: request.name, scopes: request.scopes, expiresAt }));
    if (result === null) {
      return;
    }

    this.form()?.clear();
    await this.secrets.show({
      name: request.name,
      secret: result.value.key,
      title: `API key ${request.name}`,
      label: 'API key',
      warning: 'This key is shown only once. Store it now in a secret store: Pingra keeps only a hash and cannot show it again.',
    });
    await this.load(true);
  }

  protected async revoke(key: ApiKeyDto): Promise<void> {
    const id = this.organizationId();
    const confirmed = await this.confirm.ask({
      title: 'Revoke API key?',
      message: `Programs that use ${key.name} (${key.prefix}…) are refused from their next request. This cannot be undone.`,
      action: 'Revoke',
    });
    if (id === null || !confirmed) {
      return;
    }

    this.busy.set(true);
    try {
      await firstValueFrom(this.api.revoke(id, key.id), { defaultValue: null });
      this.toast.show('The API key was revoked.');
    } catch (error) {
      await this.errors.handle(error);
    } finally {
      this.busy.set(false);
    }
    await this.load(true);
  }

  /** A lost role or organization is handled for the whole application; a full plan is shown in the form. */
  private async refused(error: ApiError): Promise<void> {
    if ((error.status === 403 && error.code !== 'plan_limit_reached') || error.status === 404) {
      await this.errors.handle(error);
    }
  }
}
