import { Component, computed, input } from '@angular/core';
import { MonitorDto } from '../../core/api/models';
import { formatInterval } from './interval';

/** Presentational: how a monitor is configured. */
@Component({
  selector: 'app-monitor-settings',
  template: `
    <section aria-labelledby="settings">
      <h2 id="settings">Settings</h2>
      <dl class="limits">
        @for (item of settings(); track item.label) {
          <div>
            <dt>{{ item.label }}</dt>
            <dd>{{ item.value }}</dd>
          </div>
        }
      </dl>
      @if (monitor().headers.length > 0) {
        <h3>Headers</h3>
        <ul class="rows">
          @for (header of monitor().headers; track header.name) {
            <li>
              <div class="main">
                <strong>{{ header.name }}</strong>
                <div class="sub">{{ header.isSecret ? '••••••' : header.value }}</div>
              </div>
              @if (header.isSecret) {
                <span class="tag">Secret</span>
              }
            </li>
          }
        </ul>
      }
      @if (monitor().body; as body) {
        <h3>Body</h3>
        <pre>{{ body }}</pre>
      }
    </section>
  `,
  styles: `
    dd {
      overflow-wrap: anywhere;
    }
    pre {
      overflow: auto;
      max-height: 20rem;
      white-space: pre-wrap;
      overflow-wrap: anywhere;
    }
  `,
})
export class MonitorSettings {
  readonly monitor = input.required<MonitorDto>();
  protected readonly settings = computed(() => {
    const m = this.monitor();
    return [
      { label: 'URL', value: m.url },
      { label: 'Method', value: m.method },
      { label: 'Interval', value: formatInterval(m.intervalSeconds) },
      { label: 'Timeout', value: `${m.timeoutSeconds} s` },
      { label: 'Expected status', value: m.expectedStatus },
      { label: 'Maximum response time', value: m.maxResponseMs === null ? 'none' : `${m.maxResponseMs} ms` },
      { label: 'Response contains', value: m.bodyContains ?? 'not checked' },
      { label: 'Failures until down', value: m.failureThreshold },
      { label: 'Successes until up', value: m.recoveryThreshold },
    ];
  });
}
