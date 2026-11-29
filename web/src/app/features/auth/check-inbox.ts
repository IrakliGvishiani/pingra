import { Component, input } from '@angular/core';

/** The same for every address, so the page never tells whether an account exists. */
@Component({
  selector: 'app-check-inbox',
  template: `
    <div role="status">
      <h1>Check your inbox</h1>
      <p>{{ text() }}</p>
    </div>
  `,
})
export class CheckInbox {
  readonly text = input.required<string>();
}
