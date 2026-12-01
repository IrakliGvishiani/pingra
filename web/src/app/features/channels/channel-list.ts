import { DatePipe } from '@angular/common';
import { Component, computed, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { deliveryText } from '../../core/api/error-messages';
import { ChannelDto } from '../../core/api/models';

/** Presentational: the channels, with actions when the role allows them. */
@Component({
  selector: 'app-channel-list',
  imports: [DatePipe, MatButton],
  template: `
    <ul class="rows">
      @for (row of rows(); track row.channel.id) {
        <li>
          <div class="main">
            <strong>{{ row.channel.name }}</strong>
            <div class="sub">{{ row.channel.target }} · {{ row.scope }}</div>
            @if (row.channel.lastTest; as test) {
              <div class="sub">
                Last test ({{ test.requestedAt | date: 'medium' }}): {{ row.test }}
                @if (test.status === 'Failed' && test.nextAttemptAt; as time) {
                  Next attempt: {{ time | date: 'medium' }}
                }
              </div>
            }
          </div>
          <span class="tag">{{ row.channel.type }}</span>
          @if (!row.channel.isEnabled) {
            <span class="tag">Disabled</span>
          }
          @if (canManage()) {
            @if (row.channel.isEnabled) {
              <button
                matButton
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="'Send test to ' + row.channel.name"
                (click)="test.emit(row.channel)"
              >
                Send test
              </button>
            }
            <button
              matButton
              type="button"
              [disabled]="busy()"
              [attr.aria-label]="'Edit ' + row.channel.name"
              (click)="edit.emit(row.channel)"
            >
              Edit
            </button>
            @if (row.channel.hasSecret) {
              <button
                matButton
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="'Rotate the secret of ' + row.channel.name"
                (click)="rotate.emit(row.channel)"
              >
                Rotate secret
              </button>
            }
            <button
              matButton
              type="button"
              [disabled]="busy()"
              [attr.aria-label]="(row.channel.isEnabled ? 'Disable ' : 'Enable ') + row.channel.name"
              (click)="toggle.emit(row.channel)"
            >
              {{ row.channel.isEnabled ? 'Disable' : 'Enable' }}
            </button>
            <button
              matButton
              type="button"
              [disabled]="busy()"
              [attr.aria-label]="'Delete ' + row.channel.name"
              (click)="remove.emit(row.channel)"
            >
              Delete
            </button>
          }
        </li>
      }
    </ul>
  `,
})
export class ChannelList {
  readonly channels = input.required<readonly ChannelDto[]>();
  readonly canManage = input(false);
  readonly busy = input(false);

  readonly test = output<ChannelDto>();
  readonly edit = output<ChannelDto>();
  readonly rotate = output<ChannelDto>();
  readonly toggle = output<ChannelDto>();
  readonly remove = output<ChannelDto>();

  protected readonly rows = computed(() =>
    this.channels().map((channel) => ({
      channel,
      scope: channel.scope === 'AllMonitors' ? 'All monitors' : monitors(channel.monitorIds.length),
      test: channel.lastTest === null ? '' : deliveryText(channel.lastTest),
    })),
  );
}

function monitors(count: number): string {
  return count === 1 ? '1 selected monitor' : `${count} selected monitors`;
}
