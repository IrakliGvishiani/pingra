import { DatePipe } from '@angular/common';
import { Component, computed, input } from '@angular/core';
import { deliveryText } from '../../core/api/error-messages';
import { DeliveryDto } from '../../core/api/models';

/** Presentational: the messages about an incident, with what happened to each in words. */
@Component({
  selector: 'app-delivery-table',
  imports: [DatePipe],
  template: `
    <div class="scroll">
      <table>
        <caption class="cdk-visually-hidden">Messages</caption>
        <thead>
          <tr>
            <th scope="col">Channel</th>
            <th scope="col">Event</th>
            <th scope="col">Status</th>
            <th scope="col">Attempts</th>
            <th scope="col">Details</th>
          </tr>
        </thead>
        <tbody>
          @for (row of rows(); track row.delivery.id) {
            <tr>
              <td>
                {{ row.delivery.channelName ?? 'Deleted channel' }}
                @if (row.delivery.channelType; as type) {
                  <span class="tag">{{ type }}</span>
                }
              </td>
              <td>{{ row.delivery.event }}</td>
              <td>
                <span class="tag" [class.failed]="row.delivery.status === 'Dead'">{{ row.delivery.status }}</span>
              </td>
              <td>{{ row.delivery.attempts }}</td>
              <td class="details">
                {{ row.text }}
                @if (row.delivery.sentAt; as time) {
                  {{ time | date: 'medium' }}
                } @else if (row.delivery.status === 'Failed' && row.delivery.nextAttemptAt; as time) {
                  Next attempt: {{ time | date: 'medium' }}
                }
              </td>
            </tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styles: `
    .scroll {
      overflow-x: auto;
    }
    table {
      width: 100%;
      border-collapse: collapse;
    }
    th,
    td {
      padding: 0.5rem 0.75rem 0.5rem 0;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
      text-align: left;
    }
    .details {
      min-width: 14rem;
    }
    .failed {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class DeliveryTable {
  readonly deliveries = input.required<readonly DeliveryDto[]>();
  protected readonly rows = computed(() => this.deliveries().map((delivery) => ({ delivery, text: deliveryText(delivery) })));
}
