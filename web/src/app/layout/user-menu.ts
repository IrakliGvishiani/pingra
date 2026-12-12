import { Component, input, output } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatDivider } from '@angular/material/divider';
import { MatMenuModule } from '@angular/material/menu';
import { RouterLink } from '@angular/router';
import { Icon } from '../core/ui/icon';
import { Theme } from '../core/ui/theme.service';

const THEMES: readonly { value: Theme; label: string }[] = [
  { value: 'system', label: 'Theme: system' },
  { value: 'light', label: 'Theme: light' },
  { value: 'dark', label: 'Theme: dark' },
];

@Component({
  selector: 'app-user-menu',
  imports: [MatButton, MatMenuModule, MatDivider, RouterLink, Icon],
  template: `
    <button matButton type="button" [matMenuTriggerFor]="menu" aria-label="Your account" data-testid="user-menu">
      <app-icon name="person" />
      <span class="name">{{ name() }}</span>
    </button>
    <mat-menu #menu>
      <a mat-menu-item routerLink="/profile">Profile</a>
      @if (platformAdmin()) {
        <a mat-menu-item routerLink="/admin">Platform admin</a>
      }
      <mat-divider />
      @for (option of themes; track option.value) {
        <button
          mat-menu-item
          type="button"
          role="menuitemradio"
          [attr.aria-checked]="option.value === theme()"
          (click)="themeSelected.emit(option.value)"
        >
          {{ option.label }}
          @if (option.value === theme()) {
            <span aria-hidden="true">✓</span>
          }
        </button>
      }
      <mat-divider />
      <button mat-menu-item type="button" (click)="signOut.emit()">Sign out</button>
    </mat-menu>
  `,
  styles: `
    .name {
      display: inline-block;
      max-width: 10rem;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
      vertical-align: middle;
    }
    @media (max-width: 599px) {
      .name {
        display: none;
      }
    }
  `,
})
export class UserMenu {
  readonly name = input.required<string>();
  readonly theme = input.required<Theme>();
  /** From the token; only decides whether the link is shown. */
  readonly platformAdmin = input(false);
  readonly themeSelected = output<Theme>();
  readonly signOut = output();

  protected readonly themes = THEMES;
}
