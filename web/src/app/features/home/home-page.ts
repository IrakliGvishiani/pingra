import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { HealthService } from '../../core/health/health.service';

export type ApiStatus =
  | { kind: 'loading' }
  | { kind: 'ok'; status: string; checkedAt: Date }
  | { kind: 'error'; message: string };

@Component({
  selector: 'app-home-page',
  imports: [DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './home-page.html',
  styleUrl: './home-page.scss',
})
export class HomePage {
  private readonly health = inject(HealthService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly apiStatus = signal<ApiStatus>({ kind: 'loading' });

  constructor() {
    this.refresh();
  }

  protected refresh(): void {
    this.apiStatus.set({ kind: 'loading' });
    this.health
      .live()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => this.apiStatus.set({ kind: 'ok', status: response.status, checkedAt: new Date() }),
        error: (error: HttpErrorResponse) =>
          this.apiStatus.set({
            kind: 'error',
            message: error.status ? `API responded with HTTP ${error.status}` : 'API unreachable',
          }),
      });
  }
}
