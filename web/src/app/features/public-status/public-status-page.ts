import { Component, DestroyRef, computed, effect, inject, input, untracked } from '@angular/core';
import { Meta, Title } from '@angular/platform-browser';
import { PublicIncidentDto, PublicState, PublicStatusPageDto } from '../../core/api/models';
import { formatDuration } from '../../core/ui/duration';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { PublicStatusApi } from './public-status-api';
import { UptimeBars } from './uptime-bars';

const BANNERS: Record<PublicState, string> = {
  operational: 'All systems operational',
  degraded: 'Some systems are degraded',
  down: 'Some systems are down',
  unknown: 'The status is not known right now',
};

const STATES: Record<PublicState, string> = { operational: 'Operational', degraded: 'Degraded', down: 'Down', unknown: 'Unknown' };

const time = (value: string) => new Date(value).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });

export function incidentLine(incident: PublicIncidentDto): string {
  const end = incident.ongoing || incident.resolvedAt === null ? 'ongoing' : time(incident.resolvedAt);
  return `${incident.monitor}: ${time(incident.startedAt)} – ${end}, ${formatDuration(incident.durationSeconds * 1000)}`;
}

/**
 * A published status page for anybody, outside the application shell. It never needs a session: the app initializer
 * does not restore one on this route, and the interceptor leaves the public API alone.
 */
@Component({
  imports: [StatePanel, UptimeBars],
  template: `
    <main class="page">
      @if (notFound()) {
        <h1>Not found</h1>
        <p>This status page does not exist.</p>
      } @else {
        <app-state-panel [loading]="status.loading()" [error]="status.error()" (retry)="load()">
          @if (status.value(); as page) {
            <h1>{{ page.title }}</h1>
            @if (page.description) {
              <p class="description">{{ page.description }}</p>
            }
            <p data-banner role="status" class="banner" [class]="page.state">{{ banner() }}</p>
            <section aria-labelledby="monitors">
              <h2 id="monitors">Systems</h2>
              @for (monitor of monitors(); track monitor.name) {
                <article data-monitor class="monitor">
                  <header>
                    <strong>{{ monitor.name }}</strong>
                    <span class="state" [class]="monitor.state">{{ monitor.stateLabel }}</span>
                    <span class="uptime">{{ monitor.uptime }}</span>
                  </header>
                  <app-uptime-bars [name]="monitor.name" [days]="monitor.days" />
                </article>
              }
            </section>
            <section aria-labelledby="history" data-incidents>
              <h2 id="history">Incidents</h2>
              @if (incidents().length === 0) {
                <p>No incidents in the last 90 days.</p>
              } @else {
                <ul>
                  @for (line of incidents(); track $index) {
                    <li>{{ line }}</li>
                  }
                </ul>
              }
            </section>
            <footer>Updated {{ updated() }} · Powered by Pingra</footer>
          }
        </app-state-panel>
      }
    </main>
  `,
  styles: `
    .page {
      max-width: 56rem;
      margin: 0 auto;
      padding: 2rem 1rem 3rem;
      color: var(--mat-sys-on-surface);
      background: var(--mat-sys-surface);
      min-height: 100dvh;
      box-sizing: border-box;
    }
    .description {
      color: var(--mat-sys-on-surface-variant);
    }
    .banner {
      padding: 1rem 1.25rem;
      border-radius: 0.75rem;
      font: var(--mat-sys-title-medium);
      background: var(--mat-sys-primary-container);
      color: var(--mat-sys-on-primary-container);
    }
    .banner.degraded {
      background: var(--mat-sys-tertiary-container);
      color: var(--mat-sys-on-tertiary-container);
    }
    .banner.down {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
    .banner.unknown {
      background: var(--mat-sys-surface-container-high);
      color: var(--mat-sys-on-surface);
    }
    .monitor {
      padding: 1rem 0;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
    }
    .monitor header {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem 1rem;
      align-items: baseline;
      margin-bottom: 0.5rem;
    }
    .state.down {
      color: var(--mat-sys-error);
    }
    .uptime {
      margin-left: auto;
      color: var(--mat-sys-on-surface-variant);
    }
    footer {
      margin-top: 2rem;
      color: var(--mat-sys-on-surface-variant);
      font: var(--mat-sys-body-small);
    }
  `,
})
export class PublicStatusPage {
  /** From the route. */
  readonly slug = input.required<string>();

  private readonly api = inject(PublicStatusApi);
  private readonly meta = inject(Meta);
  private readonly title = inject(Title);
  protected readonly status = new Loadable<PublicStatusPageDto>();
  protected readonly notFound = computed(() => this.status.error()?.status === 404);
  protected readonly banner = computed(() => BANNERS[this.status.value()?.state ?? 'unknown']);
  protected readonly monitors = computed(() =>
    (this.status.value()?.monitors ?? []).map((m) => ({
      name: m.name,
      state: m.state,
      stateLabel: STATES[m.state],
      uptime: m.uptimePercent === null ? 'No data' : `${m.uptimePercent} % uptime`,
      days: m.days,
    })),
  );
  protected readonly incidents = computed(() => (this.status.value()?.incidents ?? []).map(incidentLine));
  protected readonly updated = computed(() => {
    const page = this.status.value();
    return page ? time(page.generatedAt) : '';
  });

  constructor() {
    effect(() => {
      this.slug();
      untracked(() => void this.load());
    });
    effect(() => {
      const page = this.status.value();
      if (page) {
        this.title.setTitle(page.title);
        if (page.noIndex) {
          this.meta.updateTag({ name: 'robots', content: 'noindex' });
        } else {
          this.meta.removeTag('name="robots"');
        }
      }
    });
    inject(DestroyRef).onDestroy(() => this.meta.removeTag('name="robots"'));
  }

  protected load(): Promise<unknown> {
    return this.status.load(this.api.get(this.slug()));
  }
}
