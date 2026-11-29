import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { Router, RouterLink } from '@angular/router';
import { MonitorApi } from '../../core/api/monitor-api';
import { MonitorListDto, MonitorListItemDto } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { MonitorActions } from './monitor-actions';
import { MonitorFilter, MonitorFilters, STATES } from './monitor-filters';
import { MonitorList } from './monitor-list';

const PAGE_SIZE = 20;

@Component({
  imports: [MatButton, RouterLink, StatePanel, MonitorFilters, MonitorList],
  providers: [MonitorActions],
  template: `
    <h1>Monitors</h1>
    <div class="inline">
      @if (usage(); as text) {
        <p class="usage" role="status">{{ text }}</p>
      }
      @if (canManage()) {
        <a matButton="filled" [routerLink]="[base(), 'new']">New monitor</a>
      }
    </div>
    <app-monitor-filters [filter]="filter()" (changed)="apply($event)" />
    <app-state-panel
      [loading]="monitors.loading()"
      [error]="monitors.error()"
      [empty]="monitors.value()?.items?.length === 0"
      [emptyText]="filtered() ? 'No monitor matches these filters.' : 'There are no monitors yet.'"
      (retry)="load()"
    >
      <app-monitor-list
        [monitors]="monitors.value()?.items ?? []"
        [base]="base()"
        [canManage]="canManage()"
        [busy]="actions.busy()"
        (pause)="pause($event)"
        (resume)="resume($event)"
        (remove)="remove($event)"
      />
    </app-state-panel>
    @if (pages() > 1) {
      <nav class="inline" aria-label="Pages">
        <button matButton type="button" [disabled]="number() <= 1" (click)="go(number() - 1)">Previous</button>
        <span>Page {{ number() }} of {{ pages() }}</span>
        <button matButton type="button" [disabled]="number() >= pages()" (click)="go(number() + 1)">Next</button>
      </nav>
    }
  `,
})
export class MonitorsPage {
  // Query parameters. They come from the address bar, so anything is possible.
  readonly state = input<string>();
  readonly paused = input<string>();
  readonly search = input<string>();
  readonly page = input<string>();

  private readonly api = inject(MonitorApi);
  private readonly router = inject(Router);
  private readonly errors = inject(OrganizationErrors);
  private readonly current = inject(CurrentOrganization);
  protected readonly actions = inject(MonitorActions);

  protected readonly monitors = new Loadable<MonitorListDto>();
  protected readonly canManage = computed(() => can(this.current.role(), 'manage-monitors'));
  protected readonly base = computed(() => `/o/${this.current.organization()?.slug}/monitors`);
  protected readonly filter = computed<MonitorFilter>(() => ({
    state: STATES.find((s) => s === this.state()) ?? null,
    isPaused: this.paused() === 'true' ? true : this.paused() === 'false' ? false : null,
    search: (this.search() ?? '').slice(0, 200),
  }));
  protected readonly number = computed(() => (/^[1-9]\d{0,5}$/.test(this.page() ?? '') ? Number(this.page()) : 1));
  protected readonly filtered = computed(() => {
    const { state, isPaused, search } = this.filter();
    return state !== null || isPaused !== null || search !== '';
  });
  protected readonly pages = computed(() => Math.ceil((this.monitors.value()?.totalCount ?? 0) / PAGE_SIZE));
  protected readonly usage = computed(() => {
    const summary = this.monitors.value()?.summary;
    return summary ? `${summary.total} of ${summary.limit} monitors` : null;
  });
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    effect(() => {
      this.filter();
      this.number();
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(keep = false): Promise<void> {
    const id = this.organizationId();
    if (id === null) {
      return;
    }

    const error = await this.monitors.load(this.api.list(id, { ...this.filter(), page: this.number(), pageSize: PAGE_SIZE }), keep);
    if (error?.status === 404) {
      await this.errors.handle(error);
    }

    // The last monitor of the last page was deleted, or the address names a page that does not exist.
    if (this.monitors.value()?.items.length === 0 && this.number() > 1) {
      await this.go(Math.max(1, this.pages()));
    }
  }

  protected apply(change: Partial<MonitorFilter>): Promise<boolean> {
    const { state, isPaused, search } = { ...this.filter(), ...change };
    return this.navigate({ state, paused: isPaused, search: search || null, page: null });
  }

  protected go(page: number): Promise<boolean> {
    return this.navigate({ page: page > 1 ? page : null });
  }

  protected async pause(monitor: MonitorListItemDto): Promise<void> {
    await this.actions.pause(monitor);
    await this.load(true);
  }

  protected async resume(monitor: MonitorListItemDto): Promise<void> {
    await this.actions.resume(monitor);
    await this.load(true);
  }

  protected async remove(monitor: MonitorListItemDto): Promise<void> {
    if (await this.actions.remove(monitor)) {
      await this.load(true);
    }
  }

  private navigate(queryParams: Record<string, unknown>): Promise<boolean> {
    return this.router.navigate([this.base()], { queryParams, queryParamsHandling: 'merge' });
  }
}
