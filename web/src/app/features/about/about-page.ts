import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Example of a lazily loaded feature; real feature screens arrive in later phases. */
@Component({
  selector: 'app-about-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>About Pingra</h1>
    <p>
      Pingra checks your HTTP endpoints on a schedule, tracks response times and uptime, opens incidents when something
      breaks, sends alerts and publishes status pages.
    </p>
  `,
})
export class AboutPage {}
