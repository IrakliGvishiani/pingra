import { DatePipe } from '@angular/common';
import { Component, computed, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { RouterLink } from '@angular/router';
import { MonitorListItemDto } from '../../core/api/models';
import { formatInterval } from './interval';
import { MonitorBadges } from './monitor-badges';

/** Presentational: the monitors of one page, with actions when the role allows them. */
@Component({
  selector: 'app-monitor-list',
  imports: [DatePipe, MatButton, RouterLink, MonitorBadges],
  template: `
    <ul class="rows">
      @for (row of rows(); track row.monitor.id) {
        <li>
          <div class="main">
            <a [routerLink]="[base(), row.monitor.id]"><strong>{{ row.monitor.name }}</strong></a>
            <div class="sub url" [title]="row.monitor.url">{{ row.monitor.url }}</div>
            <div class="sub">
              Every {{ row.interval }} · Last checked:
              @if (row.monitor.lastCheckedAt; as time) {
                {{ time | date: 'medium' }}
                @if (row.monitor.lastResponseMs !== null) {
                  · {{ row.monitor.lastResponseMs }} ms
                }
                @if (row.monitor.lastErrorType; as error) {
                  · {{ error }}
                }
              } @else {
                never
              }
            </div>
          </div>
          <app-monitor-badges [state]="row.monitor.state" [isPaused]="row.monitor.isPaused" [needsSecretReentry]="row.monitor.needsSecretReentry" />
          @if (canManage()) {
            @if (row.monitor.isPaused) {
              <button
                matButton
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="'Resume ' + row.monitor.name"
                (click)="resume.emit(row.monitor)"
              >
                Resume
              </button>
            } @else {
              <button
                matButton
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="'Pause ' + row.monitor.name"
                (click)="pause.emit(row.monitor)"
              >
                Pause
              </button>
            }
            <a matButton [routerLink]="[base(), row.monitor.id, 'edit']" [attr.aria-label]="'Edit ' + row.monitor.name">Edit</a>
            <button
              matButton
              type="button"
              [disabled]="busy()"
              [attr.aria-label]="'Delete ' + row.monitor.name"
              (click)="remove.emit(row.monitor)"
            >
              Delete
            </button>
          }
        </li>
      }
    </ul>
  `,
  styles: `
    .url {
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
  `,
})
export class MonitorList {
  readonly monitors = input.required<readonly MonitorListItemDto[]>();
  /** The path of the list, for example /o/acme/monitors. */
  readonly base = input.required<string>();
  readonly canManage = input(false);
  readonly busy = input(false);

  readonly pause = output<MonitorListItemDto>();
  readonly resume = output<MonitorListItemDto>();
  readonly remove = output<MonitorListItemDto>();

  protected readonly rows = computed(() =>
    this.monitors().map((monitor) => ({ monitor, interval: formatInterval(monitor.intervalSeconds) })),
  );
}
