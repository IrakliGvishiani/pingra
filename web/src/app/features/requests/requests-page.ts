import { Component, OnDestroy, computed, effect, inject, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatProgressBar } from '@angular/material/progress-bar';
import { RouterLink } from '@angular/router';
import { Subscription, firstValueFrom } from 'rxjs';
import { ApiError } from '../../core/api/api-error';
import { errorMessage } from '../../core/api/error-messages';
import { Page } from '../../core/api/models';
import { RequestApi } from '../../core/api/request-api';
import { NotConverted, RequestRunListItem, RunResult } from '../../core/api/request-models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { CLIPBOARD } from '../../core/platform/tokens';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Loadable } from '../../core/ui/loadable';
import { ToastService } from '../../core/ui/toast.service';
import { secretParts, toCurl } from './curl';
import { previewMonitor } from './monitor-preview';
import { RequestDialogs } from './request-dialogs';
import { RequestDraft, emptyDraft, fromRun, missingValues, toRunInput } from './request-draft';
import { RequestEditor } from './request-editor';
import { RequestHistory } from './request-history';
import { fieldLabel, requestFieldMessage } from './response-format';
import { ResponsePanel } from './response-panel';

const HISTORY_PAGE_SIZE = 50;

interface Problem {
  readonly label: string | null;
  readonly text: string;
  readonly code: string;
}

interface Created {
  readonly id: string;
  readonly name: string;
  readonly notConverted: readonly NotConverted[];
}

/**
 * The request runner (docs/request-runner.md, ADR 0023): one request at a time, sent by the server through the SSRF guard. Owners,
 * Admins and Members. The answer is untrusted text (ResponsePanel); secret values stay out of the history and out of copied commands
 * unless the user includes them.
 */
@Component({
  imports: [MatButton, MatProgressBar, RouterLink, RequestEditor, RequestHistory, ResponsePanel],
  template: `
    <h1>Requests</h1>
    @if (!allowed()) {
      <p role="status">Only Owners, Admins and Members can send requests.</p>
    } @else {
      <p class="lead">
        Send one HTTP request from the Pingra server and see the answer. The history of the organization keeps the request without
        its secret values, and never the answer.
      </p>
      <div class="layout">
        <section class="work" aria-label="Request" (keydown.control.enter)="send()" (keydown.meta.enter)="send()" (keydown.escape)="cancel()">
          <app-request-editor [draft]="draft()" (changed)="edit($event)" />

          @if (missing().length > 0) {
            <p class="warning" data-missing [attr.role]="missingAlert() ? 'alert' : null">
              Not stored in the history: {{ missing().join(', ') }}. Enter the values again before sending.
            </p>
          }

          <div class="actions">
            @if (sending()) {
              <span role="status">Sending…</span>
              <button matButton="outlined" type="button" (click)="cancel()">Cancel</button>
            } @else {
              <button matButton="filled" type="button" (click)="send()">Send</button>
            }
            <button matButton type="button" (click)="copyCurl()">Copy as curl</button>
            <button matButton type="button" [disabled]="creating()" (click)="createMonitor()">Create monitor</button>
            <span class="shortcut">Ctrl+Enter sends, Escape cancels.</span>
          </div>
          @if (sending()) {
            <mat-progress-bar mode="indeterminate" aria-label="Sending the request" />
          }

          @if (problems().length > 0) {
            <div class="problems" role="alert" data-field-errors>
              <ul>
                @for (problem of problems(); track $index) {
                  <li>
                    @if (problem.label) {
                      <strong>{{ problem.label }}:</strong>
                    }
                    {{ problem.text }} <code>{{ problem.code }}</code>
                  </li>
                }
              </ul>
            </div>
          }
          @if (notice(); as notice) {
            <p class="notice" role="status">{{ notice }}</p>
          }
          @if (created(); as created) {
            <div class="created" role="status" data-created>
              <p>
                Monitor {{ created.name }} was created.
                <a [routerLink]="['/o', slug(), 'monitors', created.id]">Open the monitor</a>
              </p>
              @if (created.notConverted.length > 0) {
                <p>Not converted:</p>
                <ul>
                  @for (part of created.notConverted; track $index) {
                    <li>{{ part.part }}: {{ part.reason }}</li>
                  }
                </ul>
              }
            </div>
          }

          @if (result(); as result) {
            <app-response-panel [result]="result" />
          }
        </section>

        <app-request-history
          [runs]="runs()"
          [loading]="history.loading()"
          [error]="history.error()"
          [busy]="busy()"
          [userId]="userId()"
          [manageAll]="manageAll()"
          (load)="loadRun($event)"
          (remove)="remove($event)"
          (clear)="clear()"
          (retry)="loadHistory()"
        />
      </div>
    }
  `,
  styles: `
    .lead {
      color: var(--mat-sys-on-surface-variant);
    }
    .layout {
      display: grid;
      grid-template-columns: minmax(0, 1fr) minmax(14rem, 20rem);
      gap: 1.5rem;
      align-items: start;
    }
    @media (max-width: 960px) {
      .layout {
        grid-template-columns: minmax(0, 1fr);
      }
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem 0.75rem;
      align-items: center;
      margin: 0.75rem 0;
    }
    .shortcut,
    .notice {
      color: var(--mat-sys-on-surface-variant);
      font: var(--mat-sys-body-small);
    }
    .warning,
    .problems {
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
    .problems ul {
      margin: 0;
      padding-left: 1.25rem;
    }
    .created {
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-secondary-container);
      color: var(--mat-sys-on-secondary-container);
    }
    .created a {
      color: inherit;
    }
    app-response-panel {
      display: block;
      margin-top: 1rem;
    }
  `,
})
export class RequestsPage implements OnDestroy {
  private readonly api = inject(RequestApi);
  private readonly auth = inject(AuthService);
  private readonly current = inject(CurrentOrganization);
  private readonly errors = inject(OrganizationErrors);
  private readonly confirm = inject(ConfirmService);
  private readonly dialogs = inject(RequestDialogs);
  private readonly clipboard = inject(CLIPBOARD);
  private readonly toast = inject(ToastService);
  private running: Subscription | null = null;

  protected readonly allowed = computed(() => can(this.current.role(), 'run-requests'));
  protected readonly manageAll = computed(() => can(this.current.role(), 'manage-request-history'));
  protected readonly userId = computed(() => this.auth.claims()?.userId ?? null);
  protected readonly organizationId = computed(() => this.current.organization()?.id ?? null);
  protected readonly slug = computed(() => this.current.organization()?.slug ?? '');

  protected readonly draft = signal<RequestDraft>(emptyDraft());
  protected readonly missing = computed(() => missingValues(this.draft()));
  protected readonly missingAlert = signal(false);
  protected readonly sending = signal(false);
  protected readonly creating = signal(false);
  protected readonly busy = signal(false);
  protected readonly result = signal<RunResult | null>(null);
  protected readonly failure = signal<ApiError | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly created = signal<Created | null>(null);

  protected readonly history = new Loadable<Page<RequestRunListItem>>();
  protected readonly runs = computed(() => this.history.value()?.items ?? []);

  /** Field errors with where they belong; any other failure as its message. Both with the stable code. */
  protected readonly problems = computed<readonly Problem[]>(() => {
    const error = this.failure();
    if (error === null) {
      return [];
    }
    const fields = Object.entries(error.fields).flatMap(([path, codes]) =>
      codes.map((code) => ({ label: fieldLabel(path), text: requestFieldMessage(code), code })),
    );
    return fields.length > 0 ? fields : [{ label: null, text: errorMessage(error), code: error.code }];
  });

  constructor() {
    effect(() => {
      if (this.organizationId() !== null && this.allowed()) {
        untracked(() => void this.loadHistory());
      }
    });
  }

  ngOnDestroy(): void {
    this.running?.unsubscribe();
  }

  protected edit(draft: RequestDraft): void {
    this.draft.set(draft);
  }

  protected send(): void {
    const id = this.organizationId();
    if (id === null || this.sending()) {
      return;
    }
    if (this.missing().length > 0) {
      this.missingAlert.set(true);
      return;
    }

    this.failure.set(null);
    this.notice.set(null);
    this.sending.set(true);
    this.running = this.api.run(id, toRunInput(this.draft())).subscribe({
      next: (response) => this.result.set(response.result),
      error: (cause: unknown) => {
        this.finish();
        const error = ApiError.from(cause);
        this.result.set(null);
        this.failure.set(error);
        void this.refused(error);
      },
      complete: () => {
        this.finish();
        void this.loadHistory(true);
      },
    });
  }

  /** Unsubscribing aborts the request in the browser; the server stops the run when the connection is gone. */
  protected cancel(): void {
    if (this.running === null) {
      return;
    }
    this.running.unsubscribe();
    this.finish();
    this.notice.set('The request was cancelled.');
    void this.loadHistory(true);
  }

  protected async loadHistory(keep = false): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      const error = await this.history.load(this.api.history(id, HISTORY_PAGE_SIZE), keep);
      if (error && (error.status === 403 || error.status === 404)) {
        await this.errors.handle(error);
      }
    }
  }

  protected async loadRun(item: RequestRunListItem): Promise<void> {
    const id = this.organizationId();
    if (id === null) {
      return;
    }
    try {
      const run = await firstValueFrom(this.api.get(id, item.id));
      this.draft.set(fromRun(run));
      this.result.set(null);
      this.failure.set(null);
      this.notice.set(null);
      this.missingAlert.set(false);
    } catch (cause) {
      const error = ApiError.from(cause);
      if (error.code === 'request_run_not_found') {
        this.toast.show(errorMessage(error));
        await this.loadHistory(true);
      } else {
        await this.errors.handle(error);
      }
    }
  }

  protected async remove(item: RequestRunListItem): Promise<void> {
    const id = this.organizationId();
    const confirmed = await this.confirm.ask({
      title: 'Delete this run?',
      message: `${item.method} ${item.url} is removed from the history of the organization.`,
      action: 'Delete',
    });
    if (id === null || !confirmed) {
      return;
    }
    await this.change(() => this.api.delete(id, item.id), 'The run was deleted.');
  }

  protected async clear(): Promise<void> {
    const id = this.organizationId();
    const confirmed = await this.confirm.ask({
      title: 'Clear the history?',
      message: 'This deletes every run of the organization, also those of other members. This cannot be undone.',
      action: 'Clear history',
    });
    if (id === null || !confirmed) {
      return;
    }
    await this.change(() => this.api.clear(id), 'The history was cleared.');
  }

  protected async copyCurl(): Promise<void> {
    const draft = this.draft();
    const secrets = secretParts(draft);
    const include = secrets.length === 0 ? false : await this.dialogs.curl({ draft, secrets });
    if (include === undefined) {
      return;
    }
    const copied = await this.clipboard.write(toCurl(draft, include));
    this.toast.show(
      !copied ? 'The browser did not allow copying.' : secrets.length > 0 && !include ? 'Copied as curl without the secret values.' : 'Copied as curl.',
    );
  }

  protected async createMonitor(): Promise<void> {
    const organization = this.current.organization();
    if (organization === null) {
      return;
    }
    const preview = previewMonitor(this.draft());
    const settings = await this.dialogs.monitor({ preview, minIntervalSeconds: organization.plan.minIntervalSeconds });
    if (settings === undefined) {
      return;
    }

    this.creating.set(true);
    this.failure.set(null);
    this.created.set(null);
    try {
      const answer = await firstValueFrom(this.api.createMonitor(organization.id, { request: preview.request, ...settings }));
      const parts = new Set(preview.notConverted.map((n) => n.part));
      this.created.set({
        id: answer.monitor.id,
        name: answer.monitor.name,
        notConverted: [...preview.notConverted, ...answer.notConverted.filter((n) => !parts.has(n.part))],
      });
    } catch (cause) {
      const error = ApiError.from(cause);
      this.failure.set(error);
      await this.refused(error);
    } finally {
      this.creating.set(false);
    }
  }

  private finish(): void {
    this.running = null;
    this.sending.set(false);
  }

  private async change(request: () => ReturnType<RequestApi['clear']>, done: string): Promise<void> {
    this.busy.set(true);
    try {
      await firstValueFrom(request(), { defaultValue: null });
      this.toast.show(done);
    } catch (error) {
      await this.errors.handle(error);
    } finally {
      this.busy.set(false);
    }
    await this.loadHistory(true);
  }

  /** A lost role or organization is handled for the whole application; everything else stays on the page. */
  private async refused(error: ApiError): Promise<void> {
    if ((error.status === 403 && error.code !== 'plan_limit_reached') || error.status === 404) {
      await this.errors.handle(error);
    }
  }
}
