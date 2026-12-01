import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatCheckbox } from '@angular/material/checkbox';
import { RouterLink } from '@angular/router';
import { forkJoin, map } from 'rxjs';
import { ChannelApi } from '../../core/api/channel-api';
import { ChannelDto } from '../../core/api/models';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';

interface Choice {
  readonly channels: readonly ChannelDto[];
  readonly selected: readonly string[];
}

/** Who is told about a monitor. Saved on its own, because it is not part of the monitor. */
@Component({
  selector: 'app-monitor-notify',
  imports: [MatButton, MatCheckbox, RouterLink, StatePanel],
  template: `
    <section aria-labelledby="notify">
      <h2 id="notify">Notify</h2>
      <app-state-panel [loading]="choice.loading()" [error]="choice.error()" (retry)="load()">
        @if (choice.value(); as c) {
          @if (c.channels.length === 0) {
            <p>There are no alert channels yet. <a [routerLink]="['/o', slug(), 'channels']">Show channels</a></p>
          } @else {
            <ul class="rows">
              @for (channel of c.channels; track channel.id) {
                <li>
                  <mat-checkbox
                    [checked]="channel.scope === 'AllMonitors' || selected().has(channel.id)"
                    [disabled]="channel.scope === 'AllMonitors' || saving.busy()"
                    (change)="toggle(channel.id, $event.checked)"
                  >
                    {{ channel.name }}
                  </mat-checkbox>
                  <span class="tag">{{ channel.type }}</span>
                  @if (channel.scope === 'AllMonitors') {
                    <span class="tag">All monitors</span>
                  }
                  @if (!channel.isEnabled) {
                    <span class="tag">Disabled</span>
                  }
                </li>
              }
            </ul>
            <button matButton="outlined" type="button" [disabled]="!changed() || saving.busy()" (click)="save()">Save channels</button>
          }
        }
      </app-state-panel>
    </section>
  `,
})
export class MonitorNotify {
  readonly organizationId = input.required<string>();
  readonly slug = input.required<string>();
  readonly monitorId = input.required<string>();

  private readonly api = inject(ChannelApi);
  private readonly errors = inject(OrganizationErrors);
  private readonly toast = inject(ToastService);

  protected readonly choice = new Loadable<Choice>();
  protected readonly selected = signal<ReadonlySet<string>>(new Set());
  protected readonly saving = new Submission(null, (error) => this.errors.handle(error));
  protected readonly changed = computed(() => {
    const before = this.choice.value()?.selected ?? [];
    return before.length !== this.selected().size || before.some((id) => !this.selected().has(id));
  });

  constructor() {
    effect(() => {
      this.organizationId();
      this.monitorId();
      untracked(() => this.load());
    });
  }

  protected async load(): Promise<void> {
    const error = await this.choice.load(
      forkJoin([this.api.list(this.organizationId()), this.api.ofMonitor(this.organizationId(), this.monitorId())]).pipe(
        map(([channels, selection]) => ({ channels: channels.items, selected: selection.channelIds })),
      ),
    );
    this.selected.set(new Set(this.choice.value()?.selected ?? []));
    if (error?.status === 404 && error.code === 'not_found') {
      await this.errors.handle(error);
    }
  }

  protected toggle(id: string, checked: boolean): void {
    const next = new Set(this.selected());
    if (checked) {
      next.add(id);
    } else {
      next.delete(id);
    }
    this.selected.set(next);
  }

  protected async save(): Promise<void> {
    const result = await this.saving.run(() => this.api.selectForMonitor(this.organizationId(), this.monitorId(), [...this.selected()]));
    if (result) {
      this.toast.show('The channels were saved.');
    }
    // Also after a failure: a channel may have been deleted meanwhile.
    await this.load();
  }
}
