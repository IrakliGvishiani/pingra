import { Location } from '@angular/common';
import { Injectable, inject } from '@angular/core';

/** The #token=... of an email link: removed from the address bar at once and handed out exactly once. */
@Injectable({ providedIn: 'root' })
export class LinkToken {
  private readonly location = inject(Location);
  private captured: string | null = null;

  /** Called at startup, before the router looks at the URL, and when the fragment of an open page changes. */
  capture(): void {
    const match = /^([^#]*)#token=([A-Za-z0-9_-]+)$/.exec(this.location.path(true));
    if (match) {
      this.location.replaceState(match[1]);
      this.captured = match[2];
    }
  }

  take(): string | null {
    const token = this.captured;
    this.captured = null;
    return token;
  }
}
