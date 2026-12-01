import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IncidentApi } from '../../core/api/incident-api';
import { IncidentListItemDto, Page } from '../../core/api/models';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { IncidentList } from './incident-list';

const COUNT = 5;

/** The last incidents of the organization, or of one monitor. Loads them, and again when the version changes. */
@Component({
  selector: 'app-recent-incidents',
  imports: [RouterLink, StatePanel, IncidentList],
  template: `
    <section aria-labelledby="recent-incidents">
      <h2 id="recent-incidents">Last incidents</h2>
      <app-state-panel
        [loading]="incidents.loading()"
        [error]="incidents.error()"
        [empty]="incidents.value()?.items?.length === 0"
        emptyText="There were no incidents."
        (retry)="load()"
      >
        <app-incident-list [incidents]="incidents.value()?.items ?? []" [base]="base()" />
      </app-state-panel>
      @if (more()) {
        <p><a [routerLink]="base()">All incidents</a></p>
      }
    </section>
  `,
})
export class RecentIncidents {
  readonly organizationId = input.required<string>();
  readonly slug = input.required<string>();
  readonly monitorId = input<string | null>(null);
  readonly version = input(0);

  private readonly api = inject(IncidentApi);
  protected readonly incidents = new Loadable<Page<IncidentListItemDto>>();
  protected readonly base = computed(() => `/o/${this.slug()}/incidents`);
  protected readonly more = computed(() => this.monitorId() === null && (this.incidents.value()?.totalCount ?? 0) > 0);
  private loadedFor = '';

  constructor() {
    effect(() => {
      this.version();
      this.organizationId();
      this.monitorId();
      untracked(() => this.load());
    });
  }

  protected async load(): Promise<void> {
    const key = `${this.organizationId()}/${this.monitorId()}`;
    const source = this.api.list(this.organizationId(), { page: 1, pageSize: COUNT, monitorId: this.monitorId() });
    // A later version of the same list must not hide what is shown, not even when it fails.
    if (key === this.loadedFor && this.incidents.value() !== null) {
      await this.incidents.refresh(source);
    } else {
      this.loadedFor = key;
      await this.incidents.load(source);
    }
  }
}
