import { DatePipe } from '@angular/common';
import { Component, inject } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { map } from 'rxjs';
import { HealthService } from '../../core/health/health.service';
import { CLOCK } from '../../core/platform/tokens';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';

/** Public page that shows whether the API can be reached. */
@Component({
  selector: 'app-home-page',
  imports: [DatePipe, MatButton, StatePanel],
  template: `
    <h1>API status</h1>
    <app-state-panel [loading]="status.loading()" [error]="status.error()" (retry)="refresh()">
      @if (status.value(); as s) {
        <p data-testid="api-status"><strong>{{ s.status }}</strong></p>
        <p>Checked at {{ s.checkedAt | date: 'mediumTime' }}</p>
        <button matButton="outlined" type="button" (click)="refresh()">Check again</button>
      }
    </app-state-panel>
  `,
})
export class HomePage {
  private readonly health = inject(HealthService);
  private readonly clock = inject(CLOCK);

  protected readonly status = new Loadable<{ status: string; checkedAt: Date }>();

  constructor() {
    this.refresh();
  }

  protected refresh(): void {
    void this.status.load(
      this.health.live().pipe(map(({ status }) => ({ status, checkedAt: this.clock.now() }))),
    );
  }
}
