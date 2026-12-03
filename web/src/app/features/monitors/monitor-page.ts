import { DatePipe } from '@angular/common';
import { Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { Router, RouterLink } from '@angular/router';
import { checkNotice } from '../../core/api/error-messages';
import { MonitorApi } from '../../core/api/monitor-api';
import { MonitorDto } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { CLOCK, PAGE_VISIBILITY } from '../../core/platform/tokens';
import { Loadable } from '../../core/ui/loadable';
import { Polling } from '../../core/ui/polling';
import { StatePanel } from '../../core/ui/state-panel';
import { RecentIncidents } from '../incidents/recent-incidents';
import { MonitorActions } from './monitor-actions';
import { MonitorBadges } from './monitor-badges';
import { MonitorHistory } from './monitor-history';
import { MonitorResults } from './monitor-results';
import { MonitorSettings } from './monitor-settings';

const POLL_INTERVAL_MS = 15_000;
const AFTER_CHECK_NOW_MS = 2_000;

@Component({
  imports: [DatePipe, MatButton, RouterLink, StatePanel, MonitorBadges, MonitorHistory, MonitorResults, MonitorSettings, RecentIncidents],
  providers: [MonitorActions],
  template: `
    <app-state-panel [loading]="monitor.loading()" [error]="monitor.error()" (retry)="load()">
      @if (monitor.value(); as m) {
        <h1>{{ m.name }}</h1>
        <app-monitor-badges [state]="m.state" [isPaused]="m.isPaused" [needsSecretReentry]="m.needsSecretReentry" />
        @if (m.openIncidentId; as incident) {
          <p class="notice" role="alert">
            This monitor is down. <a [routerLink]="[incidents(), incident]">Show the incident</a>
          </p>
        }
        @if (canManage()) {
          <div class="actions">
            @if (!m.isPaused) {
              <button matButton="outlined" type="button" [disabled]="actions.busy()" (click)="checkNow(m)">Check now</button>
            }
            <a matButton="filled" [routerLink]="[base(), m.id, 'edit']">Edit</a>
            @if (m.isPaused) {
              <button matButton="outlined" type="button" [disabled]="actions.busy()" (click)="resume(m)">Resume</button>
            } @else {
              <button matButton="outlined" type="button" [disabled]="actions.busy()" (click)="pause(m)">Pause</button>
            }
            <button matButton="outlined" class="danger" type="button" [disabled]="actions.busy()" (click)="remove(m)">Delete</button>
          </div>
        }
        <p>
          Last checked
          @if (m.lastCheckedAt; as time) {
            {{ time | date: 'medium' }}: {{ lastCheck() }}
          } @else {
            never
          }
        </p>
        @if (notice(); as message) {
          <p class="notice" role="alert">{{ message }}</p>
        }
        @if (organizationId(); as organization) {
          <app-monitor-history [organizationId]="organization" [monitorId]="m.id" [version]="version()" />
          <app-monitor-results [organizationId]="organization" [monitorId]="m.id" [version]="version()" />
          <app-recent-incidents [organizationId]="organization" [slug]="slug()" [monitorId]="m.id" [version]="version()" />
        }
        <app-monitor-settings [monitor]="m" />
      }
    </app-state-panel>
    <p><a [routerLink]="base()">All monitors</a></p>
  `,
  styles: `
    .notice {
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
    .notice a {
      color: inherit;
    }
  `,
})
export class MonitorPage {
  readonly id = input.required<string>();

  private readonly api = inject(MonitorApi);
  private readonly current = inject(CurrentOrganization);
  private readonly errors = inject(OrganizationErrors);
  private readonly router = inject(Router);
  protected readonly actions = inject(MonitorActions);

  protected readonly monitor = new Loadable<MonitorDto>();
  protected readonly canManage = computed(() => can(this.current.role(), 'manage-monitors'));
  protected readonly slug = computed(() => this.current.organization()?.slug ?? '');
  protected readonly base = computed(() => `/o/${this.slug()}/monitors`);
  protected readonly incidents = computed(() => `/o/${this.slug()}/incidents`);
  protected readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  protected readonly version = signal(0);
  protected readonly lastCheck = computed(() => {
    const m = this.monitor.value();
    const answer = m?.lastStatusCode === null ? [] : [`${m?.lastStatusCode} in ${m?.lastResponseMs} ms`];
    return [...(m?.lastErrorType ? [m.lastErrorType] : []), ...answer].join(', ');
  });
  protected readonly notice = computed(() => {
    const m = this.monitor.value();
    // It stays until a check worked again, also when the last check failed for another reason.
    return checkNotice(m?.needsSecretReentry ? 'ConfigurationError' : (m?.lastErrorType ?? null));
  });
  private readonly clock = inject(CLOCK);
  private cancelSoon: (() => void) | null = null;

  constructor() {
    const polling = new Polling(this.clock, inject(PAGE_VISIBILITY), POLL_INTERVAL_MS, () => this.refresh());
    inject(DestroyRef).onDestroy(() => {
      polling.stop();
      this.cancelSoon?.();
    });
    effect(() => {
      this.id();
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(keep = false): Promise<void> {
    const organizationId = this.organizationId();
    if (organizationId !== null) {
      const error = await this.monitor.load(this.api.get(organizationId, this.id()), keep);
      if (error?.status === 404 && error.code === 'not_found') {
        await this.errors.handle(error);
      }
    }
  }

  /** Brings the page up to date without hiding what is shown. */
  private async refresh(): Promise<void> {
    const organizationId = this.organizationId();
    if (organizationId === null || this.monitor.value() === null) {
      return;
    }

    const error = await this.monitor.refresh(this.api.get(organizationId, this.id()));
    if (error?.status === 404) {
      // Deleted meanwhile, or the organization is gone.
      await (error.code === 'not_found' ? this.errors.handle(error) : this.load());
      return;
    }

    this.version.update((v) => v + 1);
  }

  protected async checkNow(monitor: MonitorDto): Promise<void> {
    if (await this.actions.checkNow(monitor)) {
      this.cancelSoon?.();
      this.cancelSoon = this.clock.schedule(() => void this.refresh(), AFTER_CHECK_NOW_MS);
    }
  }

  protected async pause(monitor: MonitorDto): Promise<void> {
    await this.actions.pause(monitor);
    await this.load(true);
    this.version.update((v) => v + 1);
  }

  protected async resume(monitor: MonitorDto): Promise<void> {
    await this.actions.resume(monitor);
    await this.load(true);
    this.version.update((v) => v + 1);
  }

  protected async remove(monitor: MonitorDto): Promise<void> {
    if (await this.actions.remove(monitor)) {
      await this.router.navigateByUrl(this.base());
    }
  }
}
