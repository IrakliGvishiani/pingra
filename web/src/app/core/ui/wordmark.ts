import { Component } from '@angular/core';

/** The Pingra wordmark: a pulse inside a ring, and the name. */
@Component({
  selector: 'app-wordmark',
  template: `
    <svg viewBox="0 0 132 32" role="img" aria-label="Pingra">
      <circle cx="16" cy="16" r="12.5" class="ring" />
      <path d="M5 16h6l3-6.5 4.5 13 3-6.5h5.5" class="pulse" />
      <text x="38" y="23.5" class="name">Pingra</text>
    </svg>
  `,
  styles: `
    svg {
      display: block;
      height: 2rem;
    }
    .ring,
    .pulse {
      fill: none;
      stroke: var(--mat-sys-primary);
      stroke-width: 2.5;
      stroke-linecap: round;
      stroke-linejoin: round;
    }
    .ring {
      opacity: 0.35;
    }
    .name {
      fill: currentColor;
      font: 600 23px system-ui, 'Segoe UI', sans-serif;
      letter-spacing: -0.3px;
    }
  `,
})
export class Wordmark {}
