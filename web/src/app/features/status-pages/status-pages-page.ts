import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { StatusPageListItemDto } from '../../core/api/models';
import { StatusPageApi } from '../../core/api/status-page-api';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { can } from '../../core/organizations/permissions';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { StatusPageEditor } from './status-page-editor';

/** Public status pages of the organization. Everybody sees the list; Owners and Admins change it. */
@Component({
  imports: [MatButton, StatePanel, StatusPageEditor],
  template: `
    <h1>Status pages</h1>
    <p class="lead">A public page at /status/… shows chosen monitors under public names to anybody, without an account.</p>
    @if (allowed()) {
      @if (selected() === undefined) {
        <button matButton="filled" type="button" (click)="selected.set(null)">New status page</button>
      }
    } @else {
      <p role="status">Only Owners and Admins can change status pages.</p>
    }

    <app-state-panel
      [loading]="pages.loading()"
      [error]="pages.error()"
      [empty]="pages.value()?.length === 0"
      emptyText="No status page yet."
      (retry)="load()"
    >
      <ul class="pages">
        @for (page of pages.value(); track page.id) {
          <li data-page>
            <strong>{{ page.title }}</strong>
            <span class="tag" [class.live]="page.isPublished">{{ page.isPublished ? 'Published' : 'Draft' }}</span>
            <span>{{ page.monitors }} {{ page.monitors === 1 ? 'monitor' : 'monitors' }}</span>
            <a data-preview [href]="'/status/' + page.slug" target="_blank" rel="noopener">/status/{{ page.slug }}</a>
            @if (allowed()) {
              <button matButton type="button" [attr.aria-label]="'Edit ' + page.title" (click)="selected.set(page.id)">Edit</button>
            }
          </li>
        }
      </ul>
    </app-state-panel>

    @if (allowed() && selected() !== undefined && organizationId(); as organizationId) {
      <app-status-page-editor
        [organizationId]="organizationId"
        [pageId]="selected() ?? null"
        (changed)="refresh()"
        (closed)="selected.set(undefined)"
      />
    }
  `,
  styles: `
    .lead {
      color: var(--mat-sys-on-surface-variant);
    }
    .pages {
      list-style: none;
      padding: 0;
    }
    .pages li {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.5rem 1rem;
      padding: 0.75rem 0;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
    }
    .tag {
      padding: 0.125rem 0.5rem;
      border-radius: 1rem;
      background: var(--mat-sys-surface-container-high);
    }
    .tag.live {
      background: var(--mat-sys-primary-container);
      color: var(--mat-sys-on-primary-container);
    }
  `,
})
export class StatusPagesPage {
  private readonly api = inject(StatusPageApi);
  private readonly current = inject(CurrentOrganization);

  protected readonly pages = new Loadable<readonly StatusPageListItemDto[]>();
  protected readonly allowed = computed(() => can(this.current.role(), 'manage-status-pages'));
  protected readonly organizationId = computed(() => this.current.organization()?.id ?? null);
  /** undefined: no editor; null: a new page; otherwise the id of the page in the editor. */
  protected readonly selected = signal<string | null | undefined>(undefined);

  constructor() {
    effect(() => {
      if (this.organizationId() !== null) {
        untracked(() => void this.load());
      }
    });
  }

  protected load(): Promise<unknown> {
    return this.pages.load(this.api.list(this.organizationId()!));
  }

  protected refresh(): Promise<unknown> {
    return this.pages.refresh(this.api.list(this.organizationId()!));
  }
}
