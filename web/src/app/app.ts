import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { MatProgressBar } from '@angular/material/progress-bar';
import { NavigationEnd, Router, RouterOutlet } from '@angular/router';
import { filter, map, take } from 'rxjs';
import { ThemeService } from './core/ui/theme.service';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, MatProgressBar],
  template: `
    @if (!ready()) {
      <mat-progress-bar mode="indeterminate" aria-label="Loading Pingra" />
    }
    <router-outlet />
  `,
})
export class App {
  /** The first page appears after the guards have waited for the session. */
  protected readonly ready = toSignal(
    inject(Router).events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map(() => true),
      take(1),
    ),
    { initialValue: false },
  );

  constructor() {
    inject(ThemeService);
  }
}
