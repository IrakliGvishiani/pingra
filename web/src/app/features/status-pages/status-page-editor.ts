import { Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatCheckbox } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { defer, firstValueFrom, of } from 'rxjs';
import { MonitorApi } from '../../core/api/monitor-api';
import { StatusPageDto } from '../../core/api/models';
import { StatusPageApi } from '../../core/api/status-page-api';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { FormError } from '../../core/ui/form-error';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';
import { MonitorChoice, StatusPageForm, createStatusPageForm, monitorChoices, toStatusPageInput } from './status-page-form';

interface Editing {
  readonly page: StatusPageDto | null;
  readonly form: StatusPageForm;
  readonly submission: Submission;
  readonly choices: MonitorChoice[];
}

/** Creates a status page, or changes, publishes and deletes the one with the given id. */
@Component({
  selector: 'app-status-page-editor',
  imports: [ReactiveFormsModule, MatButton, MatCheckbox, MatFormFieldModule, MatInput, FormError, StatePanel],
  template: `
    <section data-editor aria-labelledby="editor-title">
      <h2 id="editor-title">{{ pageId() ? 'Edit status page' : 'New status page' }}</h2>
      <app-state-panel [loading]="loading.loading()" [error]="loading.error()" (retry)="start()">
        @if (editing(); as edit) {
          @if (edit.page; as page) {
            <p class="state">
              {{ page.isPublished ? 'Published' : 'Draft: only members can see it here.' }}
              <a data-preview [href]="'/status/' + page.slug" target="_blank" rel="noopener">Open the public page</a>
            </p>
          }
          <form [formGroup]="edit.form" (submit)="save($event, edit)" novalidate>
            <mat-form-field>
              <mat-label>Address</mat-label>
              <span matTextPrefix>/status/</span>
              <input matInput formControlName="slug" autocomplete="off" />
              <mat-hint>3 to 50 lower-case letters, digits and dashes.</mat-hint>
              <mat-error><app-form-error [control]="edit.form.controls.slug" /></mat-error>
            </mat-form-field>
            <mat-form-field>
              <mat-label>Title</mat-label>
              <input matInput formControlName="title" autocomplete="off" />
              <mat-error><app-form-error [control]="edit.form.controls.title" /></mat-error>
            </mat-form-field>
            <mat-form-field>
              <mat-label>Description (optional)</mat-label>
              <textarea matInput formControlName="description" rows="2"></textarea>
              <mat-error><app-form-error [control]="edit.form.controls.description" /></mat-error>
            </mat-form-field>
            <mat-checkbox formControlName="noIndex">Ask search engines not to index this page</mat-checkbox>

            <fieldset>
              <legend>Monitors on the page</legend>
              <p class="hint">Visitors see only the public name, the state, the daily uptime and incidents. Never the address.</p>
              @for (choice of edit.choices; track choice.monitorId; let i = $index) {
                <div class="choice" [attr.data-choice]="choice.monitorId">
                  <mat-checkbox [checked]="choice.shown" (change)="choose(edit, i, { shown: $event.checked })">{{ choice.name }}</mat-checkbox>
                  @if (choice.shown) {
                    <mat-form-field subscriptSizing="dynamic">
                      <mat-label>Public name of {{ choice.name }}</mat-label>
                      <input
                        matInput
                        type="text"
                        maxlength="60"
                        [value]="choice.displayName"
                        (input)="choose(edit, i, { displayName: $any($event.target).value })"
                      />
                    </mat-form-field>
                  }
                </div>
              } @empty {
                <p>This organization has no monitors yet.</p>
              }
            </fieldset>

            <app-form-error [error]="edit.submission.error() ?? action.error()" />
            <div class="actions">
              <button matButton="filled" type="submit" [disabled]="edit.submission.busy()">Save</button>
              @if (edit.page; as page) {
                @if (page.isPublished) {
                  <button matButton="outlined" type="button" [disabled]="action.busy()" (click)="unpublish(page)">Unpublish</button>
                } @else {
                  <button matButton="outlined" type="button" [disabled]="action.busy()" (click)="publish(page)">Publish</button>
                }
                <button matButton type="button" class="danger" [disabled]="action.busy()" (click)="remove(page)">Delete</button>
              }
              <button matButton type="button" (click)="closed.emit()">Close</button>
            </div>
          </form>
        }
      </app-state-panel>
    </section>
  `,
  styles: `
    form {
      display: grid;
      gap: 0.75rem;
      max-width: 44rem;
    }
    fieldset {
      border: 1px solid var(--mat-sys-outline-variant);
      border-radius: 0.5rem;
      padding: 0.75rem 1rem;
    }
    .choice {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.5rem 1rem;
      padding: 0.25rem 0;
    }
    .hint {
      margin: 0 0 0.5rem;
      color: var(--mat-sys-on-surface-variant);
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem;
    }
    .danger {
      color: var(--mat-sys-error);
    }
  `,
})
export class StatusPageEditor {
  readonly organizationId = input.required<string>();
  /** Null for a new page. */
  readonly pageId = input<string | null>(null);
  /** A page was created, changed, published or deleted: the list is out of date. */
  readonly changed = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(StatusPageApi);
  private readonly monitors = inject(MonitorApi);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);

  protected readonly loading = new Loadable<Editing>();
  protected readonly editing = signal<Editing | null>(null);
  protected readonly action = new Submission();

  constructor() {
    effect(() => {
      this.organizationId();
      this.pageId();
      untracked(() => void this.start());
    });
  }

  protected async start(): Promise<void> {
    const organizationId = this.organizationId();
    const id = this.pageId();
    this.editing.set(null);
    await this.loading.load(
      defer(async () => {
        // Both at once: the page and the monitors to choose from.
        const [page, monitors] = await Promise.all([
          firstValueFrom(id === null ? of(null) : this.api.get(organizationId, id)),
          this.monitors.names(organizationId),
        ]);
        return this.edit(page, monitors);
      }),
    );
    this.editing.set(this.loading.value());
  }

  protected choose(edit: Editing, index: number, change: Partial<MonitorChoice>): void {
    const choices = edit.choices.map((c, i) => (i === index ? { ...c, ...change } : c));
    this.editing.set({ ...edit, choices });
  }

  protected async save(event: Event, edit: Editing): Promise<void> {
    event.preventDefault();
    const input = toStatusPageInput(edit.form.getRawValue(), edit.choices);
    const organizationId = this.organizationId();
    const result = await edit.submission.run(() =>
      edit.page === null ? this.api.create(organizationId, input) : this.api.update(organizationId, edit.page.id, input),
    );
    if (result === null) {
      return;
    }

    this.toast.show('Status page saved.');
    this.changed.emit();
    if (edit.page === null) {
      this.closed.emit();
    } else {
      this.editing.set({ ...edit, page: result.value });
    }
  }

  protected publish(page: StatusPageDto): Promise<void> {
    return this.change(() => this.api.publish(this.organizationId(), page.id), 'Status page published.');
  }

  protected unpublish(page: StatusPageDto): Promise<void> {
    return this.change(() => this.api.unpublish(this.organizationId(), page.id), 'Status page unpublished.');
  }

  protected async remove(page: StatusPageDto): Promise<void> {
    const sure = await this.confirm.ask({
      title: `Delete ${page.title}?`,
      message: `The page at /status/${page.slug} disappears for everybody. The monitors stay.`,
      action: 'Delete',
    });
    if (!sure) {
      return;
    }

    const result = await this.action.run(() => this.api.delete(this.organizationId(), page.id));
    if (result !== null) {
      this.toast.show('Status page deleted.');
      this.changed.emit();
      this.closed.emit();
    }
  }

  private async change(request: () => ReturnType<StatusPageApi['publish']>, message: string): Promise<void> {
    const result = await this.action.run(request);
    const edit = this.editing();
    if (result !== null && edit !== null) {
      this.editing.set({ ...edit, page: result.value });
      this.toast.show(message);
      this.changed.emit();
    }
  }

  private edit(page: StatusPageDto | null, monitors: readonly { id: string; name: string }[]): Editing {
    const form = createStatusPageForm(page);
    return { page, form, submission: new Submission(form), choices: monitorChoices(monitors, page) };
  }
}
