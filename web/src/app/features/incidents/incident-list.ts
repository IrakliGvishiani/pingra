import { DatePipe } from '@angular/common';
import { Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { causeText } from '../../core/api/error-messages';
import { IncidentListItemDto } from '../../core/api/models';
import { CLOCK } from '../../core/platform/tokens';
import { formatDuration } from '../../core/ui/duration';

/** Presentational: incidents, each with a link to its page. */
@Component({
  selector: 'app-incident-list',
  imports: [DatePipe, RouterLink],
  template: `
    <ul class="rows">
      @for (row of rows(); track row.incident.id) {
        <li>
          <div class="main">
            <a [routerLink]="[base(), row.incident.id]"><strong>{{ row.incident.monitorName }}</strong></a>
            <div class="sub">{{ row.cause }} · {{ row.incident.startedAt | date: 'medium' }} · {{ row.duration }}</div>
          </div>
          <span class="tag" [class.open]="row.incident.status === 'Open'">{{ row.incident.status }}</span>
        </li>
      }
    </ul>
  `,
  styles: `
    .open {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class IncidentList {
  readonly incidents = input.required<readonly IncidentListItemDto[]>();
  /** The path of the incidents, for example /o/acme/incidents. */
  readonly base = input.required<string>();

  private readonly clock = inject(CLOCK);
  protected readonly rows = computed(() =>
    this.incidents().map((incident) => ({ incident, cause: causeText(incident.cause), duration: lasted(incident, this.clock.now()) })),
  );
}

export function lasted({ startedAt, resolvedAt }: IncidentListItemDto, now: Date): string {
  const end = resolvedAt === null ? now.getTime() : Date.parse(resolvedAt);
  return formatDuration(end - Date.parse(startedAt));
}
