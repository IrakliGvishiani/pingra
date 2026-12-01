import { DatePipe } from '@angular/common';
import { Component, DestroyRef, computed, effect, inject, input, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { causeText, resolvedText } from '../../core/api/error-messages';
import { IncidentApi } from '../../core/api/incident-api';
import { IncidentDto } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { CLOCK, PAGE_VISIBILITY } from '../../core/platform/tokens';
import { Loadable } from '../../core/ui/loadable';
import { Polling } from '../../core/ui/polling';
import { StatePanel } from '../../core/ui/state-panel';
import { DeliveryTable } from './delivery-table';
import { lasted } from './incident-list';

const POLL_INTERVAL_MS = 15_000;

@Component({
  imports: [DatePipe, RouterLink, StatePanel, DeliveryTable],
  template: `
    <app-state-panel [loading]="incident.loading()" [error]="incident.error()" (retry)="load()">
      @if (incident.value(); as i) {
        <h1>
          Incident of
          <a [routerLink]="[base(), 'monitors', i.incident.monitorId]">{{ i.incident.monitorName }}</a>
        </h1>
        <span class="tag" [class.open]="i.incident.status === 'Open'">{{ i.incident.status }}</span>
        <section aria-labelledby="timeline">
          <h2 id="timeline">Timeline</h2>
          <dl class="limits">
            <div>
              <dt>Started</dt>
              <dd>{{ i.incident.startedAt | date: 'medium' }}</dd>
            </div>
            <div>
              <dt>Resolved</dt>
              <dd>
                @if (i.incident.resolvedAt; as time) {
                  {{ time | date: 'medium' }}
                } @else {
                  not yet
                }
              </dd>
            </div>
            @for (fact of facts(); track fact.label) {
              <div>
                <dt>{{ fact.label }}</dt>
                <dd>{{ fact.value }}</dd>
              </div>
            }
          </dl>
        </section>
        <section aria-labelledby="messages">
          <h2 id="messages">Messages</h2>
          @if (i.deliveries.length > 0) {
            <app-delivery-table [deliveries]="i.deliveries" />
          } @else {
            <p>Nobody was told: no enabled channel was responsible for this monitor.</p>
          }
        </section>
      }
    </app-state-panel>
    <p><a [routerLink]="[base(), 'incidents']">All incidents</a></p>
  `,
  styles: `
    .open {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class IncidentPage {
  readonly id = input.required<string>();

  private readonly api = inject(IncidentApi);
  private readonly current = inject(CurrentOrganization);
  private readonly errors = inject(OrganizationErrors);
  private readonly clock = inject(CLOCK);

  protected readonly incident = new Loadable<IncidentDto>();
  protected readonly base = computed(() => `/o/${this.current.organization()?.slug}`);
  protected readonly facts = computed(() => {
    const incident = this.incident.value()?.incident;
    return incident
      ? [
          { label: 'Duration', value: lasted(incident, this.clock.now()) },
          { label: 'Cause', value: causeText(incident.cause) },
          { label: 'Last status code', value: incident.lastStatusCode ?? 'no answer' },
          { label: 'Failed checks', value: incident.failedChecks },
          ...(incident.resolvedReason ? [{ label: 'Ended because', value: resolvedText(incident.resolvedReason) }] : []),
        ]
      : [];
  });
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
    const polling = new Polling(this.clock, inject(PAGE_VISIBILITY), POLL_INTERVAL_MS, () => this.refresh());
    inject(DestroyRef).onDestroy(() => polling.stop());
    effect(() => {
      this.id();
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(): Promise<void> {
    const organizationId = this.organizationId();
    if (organizationId !== null) {
      const error = await this.incident.load(this.api.get(organizationId, this.id()));
      if (error?.status === 404 && error.code === 'not_found') {
        await this.errors.handle(error);
      }
    }
  }

  /** Brings the page up to date without hiding what is shown. */
  private async refresh(): Promise<void> {
    const organizationId = this.organizationId();
    if (organizationId === null || this.incident.value() === null) {
      return;
    }

    const error = await this.incident.refresh(this.api.get(organizationId, this.id()));
    if (error?.status === 404) {
      // Deleted with its monitor, or the organization is gone.
      await (error.code === 'not_found' ? this.errors.handle(error) : this.load());
    }
  }
}
