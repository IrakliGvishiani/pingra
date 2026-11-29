import { Component } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { RouterLink } from '@angular/router';

@Component({
  imports: [MatButton, RouterLink],
  template: `
    <h1>Organization not available</h1>
    <p role="status">This organization is gone, or you are not a member (any more).</p>
    <a matButton="filled" routerLink="/">Continue</a>
  `,
})
export class GonePage {}
