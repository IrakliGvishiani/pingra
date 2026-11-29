import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { Router, RouterLink } from '@angular/router';
import { MonitorApi } from '../../core/api/monitor-api';
import { MonitorDto } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { formatInterval } from './interval';
import { MonitorActions } from './monitor-actions';
import { MonitorBadges } from './monitor-badges';

@Component({
  imports: [DatePipe, MatButton, MatCardModule, RouterLink, StatePanel, MonitorBadges],
  providers: [MonitorActions],
  template: `
    <app-state-panel [loading]="monitor.loading()" [error]="monitor.error()" (retry)="load()">
      @if (monitor.value(); as m) {
        <h1>{{ m.name }}</h1>
        <app-monitor-badges [state]="m.state" [isPaused]="m.isPaused" />
        @if (canManage()) {
          <div class="actions">
            <a matButton="filled" [routerLink]="[base(), m.id, 'edit']">Edit</a>
            @if (m.isPaused) {
              <button matButton="outlined" type="button" [disabled]="actions.busy()" (click)="resume(m)">Resume</button>
            } @else {
              <button matButton="outlined" type="button" [disabled]="actions.busy()" (click)="pause(m)">Pause</button>
            }
            <button matButton="outlined" class="danger" type="button" [disabled]="actions.busy()" (click)="remove(m)">Delete</button>
          </div>
        }
        <section aria-labelledby="settings">
          <h2 id="settings">Settings</h2>
          <dl class="limits">
            @for (item of settings(); track item.label) {
              <div>
                <dt>{{ item.label }}</dt>
                <dd>{{ item.value }}</dd>
              </div>
            }
            <div>
              <dt>Last checked</dt>
              <dd>
                @if (m.lastCheckedAt; as time) {
                  {{ time | date: 'medium' }}
                } @else {
                  never
                }
              </dd>
            </div>
          </dl>
          @if (m.headers.length > 0) {
            <h3>Headers</h3>
            <ul class="rows">
              @for (header of m.headers; track header.name) {
                <li>
                  <div class="main">
                    <strong>{{ header.name }}</strong>
                    <div class="sub">{{ header.isSecret ? '••••••' : header.value }}</div>
                  </div>
                  @if (header.isSecret) {
                    <span class="tag">Secret</span>
                  }
                </li>
              }
            </ul>
          }
          @if (m.body; as body) {
            <h3>Body</h3>
            <pre>{{ body }}</pre>
          }
        </section>
        <div class="cards">
          <mat-card appearance="outlined">
            <mat-card-header><mat-card-title>Results</mat-card-title></mat-card-header>
            <mat-card-content><p>Results appear here once checks run.</p></mat-card-content>
          </mat-card>
          <mat-card appearance="outlined">
            <mat-card-header><mat-card-title>Incidents</mat-card-title></mat-card-header>
            <mat-card-content><p>Incidents appear here once alerting is available.</p></mat-card-content>
          </mat-card>
        </div>
      }
    </app-state-panel>
    <p><a [routerLink]="base()">All monitors</a></p>
  `,
  styles: `
    dd {
      overflow-wrap: anywhere;
    }
    pre {
      overflow: auto;
      max-height: 20rem;
      white-space: pre-wrap;
      overflow-wrap: anywhere;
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
  protected readonly base = computed(() => `/o/${this.current.organization()?.slug}/monitors`);
  protected readonly settings = computed(() => {
    const m = this.monitor.value();
    return m
      ? [
          { label: 'URL', value: m.url },
          { label: 'Method', value: m.method },
          { label: 'Interval', value: formatInterval(m.intervalSeconds) },
          { label: 'Timeout', value: `${m.timeoutSeconds} s` },
          { label: 'Expected status', value: m.expectedStatus },
          { label: 'Maximum response time', value: m.maxResponseMs === null ? 'none' : `${m.maxResponseMs} ms` },
          { label: 'Response contains', value: m.bodyContains ?? 'not checked' },
          { label: 'Failures until down', value: m.failureThreshold },
          { label: 'Successes until up', value: m.recoveryThreshold },
        ]
      : [];
  });
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);

  constructor() {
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

  protected async pause(monitor: MonitorDto): Promise<void> {
    await this.actions.pause(monitor);
    await this.load(true);
  }

  protected async resume(monitor: MonitorDto): Promise<void> {
    await this.actions.resume(monitor);
    await this.load(true);
  }

  protected async remove(monitor: MonitorDto): Promise<void> {
    if (await this.actions.remove(monitor)) {
      await this.router.navigateByUrl(this.base());
    }
  }
}
