import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { Router } from '@angular/router';
import { IncidentApi } from '../../core/api/incident-api';
import { IncidentListItemDto, IncidentStatus, Page } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { IncidentList } from './incident-list';

const PAGE_SIZE = 20;
const FILTERS: readonly { status: IncidentStatus | null; label: string }[] = [
  { status: null, label: 'All' },
  { status: 'Open', label: 'Open' },
  { status: 'Resolved', label: 'Resolved' },
];

@Component({
  imports: [MatButton, StatePanel, IncidentList],
  template: `
    <h1>Incidents</h1>
    <div class="inline" role="group" aria-label="Status">
      @for (filter of filters; track filter.label) {
        <button matButton="outlined" type="button" [attr.aria-pressed]="filter.status === selected()" (click)="select(filter.status)">
          {{ filter.label }}
        </button>
      }
    </div>
    <app-state-panel
      [loading]="incidents.loading()"
      [error]="incidents.error()"
      [empty]="incidents.value()?.items?.length === 0"
      [emptyText]="selected() === null ? 'There are no incidents.' : 'No incident has this status.'"
      (retry)="load()"
    >
      <app-incident-list [incidents]="incidents.value()?.items ?? []" [base]="base()" />
    </app-state-panel>
    @if (pages() > 1) {
      <nav class="inline" aria-label="Pages">
        <button matButton type="button" [disabled]="number() <= 1" (click)="go(number() - 1)">Newer</button>
        <span>Page {{ number() }} of {{ pages() }}</span>
        <button matButton type="button" [disabled]="number() >= pages()" (click)="go(number() + 1)">Older</button>
      </nav>
    }
  `,
  styles: `
    [aria-pressed='true'] {
      --mat-button-outlined-outline-color: var(--mat-sys-primary);
      font-weight: 700;
    }
  `,
})
export class IncidentsPage {
  // Query parameters. They come from the address bar, so anything is possible.
  readonly status = input<string>();
  readonly page = input<string>();

  private readonly api = inject(IncidentApi);
  private readonly router = inject(Router);
  private readonly errors = inject(OrganizationErrors);
  private readonly current = inject(CurrentOrganization);

  protected readonly filters = FILTERS;
  protected readonly incidents = new Loadable<Page<IncidentListItemDto>>();
  protected readonly base = computed(() => `/o/${this.current.organization()?.slug}/incidents`);
  protected readonly selected = computed(() => FILTERS.find((f) => f.status === this.status())?.status ?? null);
  protected readonly number = computed(() => (/^[1-9]\d{0,5}$/.test(this.page() ?? '') ? Number(this.page()) : 1));
  protected readonly pages = computed(() => Math.ceil((this.incidents.value()?.totalCount ?? 0) / PAGE_SIZE));
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    effect(() => {
      this.selected();
      this.number();
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(): Promise<void> {
    const id = this.organizationId();
    if (id === null) {
      return;
    }

    const error = await this.incidents.load(
      this.api.list(id, { page: this.number(), pageSize: PAGE_SIZE, status: this.selected() }),
    );
    if (error?.status === 404) {
      await this.errors.handle(error);
    }

    // The address names a page that does not exist (any more).
    if (this.incidents.value()?.items.length === 0 && this.number() > 1) {
      await this.go(Math.max(1, this.pages()));
    }
  }

  protected select(status: IncidentStatus | null): Promise<boolean> {
    return this.navigate({ status, page: null });
  }

  protected go(page: number): Promise<boolean> {
    return this.navigate({ page: page > 1 ? page : null });
  }

  private navigate(queryParams: Record<string, unknown>): Promise<boolean> {
    return this.router.navigate([this.base()], { queryParams, queryParamsHandling: 'merge' });
  }
}
