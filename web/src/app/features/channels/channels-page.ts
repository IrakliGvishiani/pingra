import { Component, DestroyRef, computed, effect, inject, untracked } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { defer, firstValueFrom } from 'rxjs';
import { ChannelApi } from '../../core/api/channel-api';
import { MonitorApi } from '../../core/api/monitor-api';
import { ChannelDto, Page } from '../../core/api/models';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OrganizationErrors } from '../../core/organizations/organization-errors';
import { can } from '../../core/organizations/permissions';
import { CLOCK } from '../../core/platform/tokens';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { Loadable } from '../../core/ui/loadable';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';
import { ChannelDialogService } from './channel-dialog';
import { ChannelList } from './channel-list';
import { SecretDialogService } from './secret-dialog';

const MONITOR_PAGE = 100;
const TEST_REFRESH_MS = 2_000;
const TEST_REFRESHES = 8;

@Component({
  imports: [MatButton, StatePanel, ChannelList],
  template: `
    <h1>Alert channels</h1>
    <div class="inline">
      @if (usage(); as text) {
        <p role="status">{{ text }}</p>
      }
      @if (canManage()) {
        <button matButton="filled" type="button" [disabled]="action.busy()" (click)="edit(null)">New channel</button>
      }
    </div>
    <app-state-panel
      [loading]="channels.loading()"
      [error]="channels.error()"
      [empty]="channels.value()?.items?.length === 0"
      emptyText="There are no alert channels yet. Nobody is told when a monitor goes down."
      (retry)="load()"
    >
      <app-channel-list
        [channels]="channels.value()?.items ?? []"
        [canManage]="canManage()"
        [busy]="action.busy()"
        (test)="test($event)"
        (edit)="edit($event)"
        (rotate)="rotate($event)"
        (toggle)="toggle($event)"
        (remove)="remove($event)"
      />
    </app-state-panel>
  `,
})
export class ChannelsPage {
  private readonly api = inject(ChannelApi);
  private readonly monitors = inject(MonitorApi);
  private readonly current = inject(CurrentOrganization);
  private readonly errors = inject(OrganizationErrors);
  private readonly confirm = inject(ConfirmService);
  private readonly dialogs = inject(ChannelDialogService);
  private readonly secrets = inject(SecretDialogService);
  private readonly toast = inject(ToastService);
  private readonly clock = inject(CLOCK);

  protected readonly channels = new Loadable<Page<ChannelDto>>();
  protected readonly action = new Submission(null, (error) => this.errors.handle(error));
  protected readonly canManage = computed(() => can(this.current.role(), 'manage-channels'));
  protected readonly usage = computed(() => {
    const page = this.channels.value();
    const limit = this.current.organization()?.plan.maxChannels;
    return page && limit !== undefined ? `${page.totalCount} of ${limit} channels` : null;
  });
  private readonly organizationId = computed(() => this.current.organization()?.id ?? null);
  private cancelRefresh: (() => void) | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.cancelRefresh?.());
    effect(() => {
      if (this.organizationId() !== null) {
        untracked(() => this.load());
      }
    });
  }

  protected async load(keep = false): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      const error = await this.channels.load(this.api.list(id), keep);
      if (error?.status === 404) {
        await this.errors.handle(error);
      }
    }
  }

  protected async edit(channel: ChannelDto | null): Promise<void> {
    const id = this.requireId();
    const monitors = await this.action.run(() => defer(() => this.allMonitors(id)));
    if (monitors === null) {
      return;
    }

    const result = await this.dialogs.edit({ organizationId: id, channel, monitors: monitors.value });
    if (result === null) {
      return;
    }
    if ('refused' in result) {
      await this.errors.handle(result.refused);
    } else {
      this.toast.show(`${result.saved.channel.name} was saved.`);
      await this.reveal(result.saved.channel.name, result.saved.signingSecret);
    }
    await this.load(true);
  }

  protected async rotate(channel: ChannelDto): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: `Rotate the secret of ${channel.name}?`,
      message: 'The current secret stops working at once. Your receiver refuses messages until it has the new one.',
      action: 'Rotate',
    });
    const result = confirmed ? await this.action.run(() => this.api.rotateSecret(this.requireId(), channel.id)) : null;
    if (result) {
      await this.reveal(channel.name, result.value.signingSecret);
      await this.load(true);
    }
  }

  protected async toggle(channel: ChannelDto): Promise<void> {
    const isEnabled = !channel.isEnabled;
    if (await this.action.run(() => this.api.update(this.requireId(), channel.id, { isEnabled }))) {
      this.toast.show(`${channel.name} is ${isEnabled ? 'enabled' : 'disabled'}.`);
    }
    await this.load(true);
  }

  protected async remove(channel: ChannelDto): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: `Delete ${channel.name}?`,
      message: 'Messages that are waiting for this channel will not be sent. This cannot be undone.',
      action: 'Delete',
    });
    if (confirmed) {
      if (await this.action.run(() => this.api.remove(this.requireId(), channel.id))) {
        this.toast.show(`${channel.name} was deleted.`);
      }
      await this.load(true);
    }
  }

  protected async test(channel: ChannelDto): Promise<void> {
    if (await this.action.run(() => this.api.test(this.requireId(), channel.id))) {
      this.toast.show(`A test message to ${channel.name} is on its way.`);
      await this.load(true);
      this.watch(channel.id, TEST_REFRESHES);
    }
  }

  /** Shows what became of the test. Ends when it is decided, or after some time. */
  private watch(channelId: string, left: number): void {
    this.cancelRefresh?.();
    const status = this.channels.value()?.items.find((c) => c.id === channelId)?.lastTest?.status;
    if (left > 0 && status === 'Pending') {
      this.cancelRefresh = this.clock.schedule(() => void this.refresh(channelId, left - 1), TEST_REFRESH_MS);
    }
  }

  private async refresh(channelId: string, left: number): Promise<void> {
    const id = this.organizationId();
    if (id !== null) {
      await this.channels.refresh(this.api.list(id));
      this.watch(channelId, left);
    }
  }

  private async reveal(name: string, secret: string | null): Promise<void> {
    if (secret !== null) {
      await this.secrets.show({ name, secret });
    }
  }

  private async allMonitors(organizationId: string): Promise<readonly { id: string; name: string }[]> {
    const all: { id: string; name: string }[] = [];
    for (let page = 1; ; page++) {
      const { items, totalCount } = await firstValueFrom(this.monitors.list(organizationId, { page, pageSize: MONITOR_PAGE }));
      all.push(...items.map(({ id, name }) => ({ id, name })));
      if (items.length === 0 || all.length >= totalCount) {
        return all;
      }
    }
  }

  private requireId(): string {
    return this.organizationId()!;
  }
}
