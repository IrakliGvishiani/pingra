import { Component, computed, input } from '@angular/core';
import { MatTab, MatTabGroup } from '@angular/material/tabs';
import { RunResult } from '../../core/api/request-models';
import { formatSize, prettyBody, runErrorText } from './response-format';

/**
 * The answer of a run. Everything in it comes from the target and is untrusted: it is bound as text only (interpolation), never as
 * HTML, never as a link, never as a URL of an element (check-source.mjs refuses raw HTML anywhere in the client).
 */
@Component({
  selector: 'app-response-panel',
  imports: [MatTab, MatTabGroup],
  template: `
    <section data-response aria-labelledby="response-title">
      <h2 id="response-title">Response</h2>
      <div class="summary">
        @if (result().statusCode !== null) {
          <span class="tag" data-status [class]="statusClass()">{{ result().statusCode }} {{ result().reason }}</span>
        }
        <span data-time>{{ result().timings.totalMs }} ms</span>
        @if (size(); as size) {
          <span data-size>{{ size }}</span>
        }
      </div>

      @if (result().error; as error) {
        <div class="error" role="alert" data-run-error>
          <p>{{ errorText() }}</p>
          <p>Code: <code>{{ error.code }}</code></p>
        </div>
        @if (result().redirects.length > 0) {
          <h3>Redirects before the failure</h3>
          <ol class="redirects">
            @for (hop of result().redirects; track $index) {
              <li data-redirect><span class="code">{{ hop.statusCode }}</span> <span class="location">{{ hop.location }}</span></li>
            }
          </ol>
        }
      } @else {
        <mat-tab-group animationDuration="0ms" mat-stretch-tabs="false">
          <mat-tab label="Body">
            @if (result().truncated) {
              <p class="notice" data-notice>The answer was longer than the limit; only the first {{ size() }} was read.</p>
            }
            @if (body(); as body) {
              <pre data-body [class.json]="body.json" tabindex="0" aria-label="Response body">{{ body.text }}</pre>
            } @else if (result().bodyNotShown === 'binary') {
              <p class="notice" data-notice>Not shown: binary content ({{ result().contentType ?? 'no type' }}, {{ size() }}).</p>
            } @else {
              <p class="notice" data-notice>The answer has no body.</p>
            }
          </mat-tab>
          <mat-tab label="Headers">
            @if (result().headersTruncated) {
              <p class="notice" data-notice>More headers were sent than are shown.</p>
            }
            <table class="headers">
              <caption class="visually-hidden">Response headers</caption>
              <tbody>
                @for (header of result().headers; track $index) {
                  <tr data-header-row>
                    <th scope="row">{{ header.name }}</th>
                    <td>{{ header.value }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </mat-tab>
          <mat-tab [label]="'Redirects (' + result().redirects.length + ')'">
            @if (result().redirects.length === 0) {
              <p class="notice">No redirects.</p>
            }
            <ol class="redirects">
              @for (hop of result().redirects; track $index) {
                <li data-redirect><span class="code">{{ hop.statusCode }}</span> <span class="location">{{ hop.location }}</span></li>
              }
            </ol>
          </mat-tab>
        </mat-tab-group>
      }
    </section>
  `,
  styles: `
    h2 {
      margin: 0 0 0.5rem;
      font: var(--mat-sys-title-medium);
    }
    .summary {
      display: flex;
      flex-wrap: wrap;
      gap: 1rem;
      align-items: center;
    }
    .tag.ok {
      background: var(--mat-sys-tertiary-container);
      color: var(--mat-sys-on-tertiary-container);
    }
    .tag.bad {
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
    .error {
      margin-top: 0.75rem;
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
    .error p {
      margin: 0.25rem 0;
    }
    .notice {
      color: var(--mat-sys-on-surface-variant);
    }
    pre {
      max-height: 32rem;
      margin: 0.75rem 0 0;
      padding: 0.75rem;
      overflow: auto;
      border-radius: 0.5rem;
      background: var(--mat-sys-surface-container);
      color: var(--mat-sys-on-surface);
      white-space: pre-wrap;
      overflow-wrap: anywhere;
    }
    .headers {
      border-collapse: collapse;
      width: 100%;
    }
    .headers th,
    .headers td {
      padding: 0.375rem 0.5rem;
      border-bottom: 1px solid var(--mat-sys-outline-variant);
      text-align: left;
      vertical-align: top;
      overflow-wrap: anywhere;
    }
    .headers th {
      width: 30%;
      font-weight: 500;
    }
    .redirects .location {
      overflow-wrap: anywhere;
    }
    .visually-hidden {
      position: absolute;
      width: 1px;
      height: 1px;
      overflow: hidden;
      clip: rect(0 0 0 0);
    }
  `,
})
export class ResponsePanel {
  readonly result = input.required<RunResult>();

  protected readonly size = computed(() => {
    const size = this.result().size;
    return size === null ? null : formatSize(size);
  });
  protected readonly body = computed(() => {
    const { body, contentType } = this.result();
    return body === null ? null : prettyBody(body, contentType);
  });
  protected readonly errorText = computed(() => runErrorText(this.result().error?.code ?? ''));
  protected readonly statusClass = computed(() => {
    const status = this.result().statusCode ?? 0;
    return `tag ${status >= 200 && status < 400 ? 'ok' : status >= 400 ? 'bad' : ''}`.trim();
  });
}
