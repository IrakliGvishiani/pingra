import { Component } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { Wordmark } from '../core/ui/wordmark';

@Component({
  imports: [RouterOutlet, RouterLink, Wordmark],
  template: `
    <header><a routerLink="/" class="brand"><app-wordmark /></a></header>
    <main id="content"><router-outlet /></main>
  `,
  styles: `
    :host {
      display: flex;
      flex-direction: column;
      align-items: center;
      min-height: 100vh;
      padding: 2rem 1rem;
      box-sizing: border-box;
    }
    main {
      width: 100%;
      max-width: 26rem;
      margin-top: 2rem;
    }
    .brand {
      color: inherit;
    }
  `,
})
export class PublicLayout {}
