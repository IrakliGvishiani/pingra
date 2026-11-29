import { Component, input } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MatMenuModule } from '@angular/material/menu';
import { RouterLink } from '@angular/router';
import { OrganizationDto, OrganizationSummaryDto } from '../core/api/models';
import { Icon } from '../core/ui/icon';

@Component({
  selector: 'app-organization-switcher',
  imports: [MatButton, MatMenuModule, RouterLink, Icon],
  template: `
    <button matButton type="button" [matMenuTriggerFor]="menu" aria-label="Switch organization" data-testid="switcher">
      <span class="name">{{ current()?.name ?? 'Organizations' }}</span>
      <app-icon name="expand" />
    </button>
    <mat-menu #menu>
      @for (organization of organizations(); track organization.id) {
        <a mat-menu-item [routerLink]="['/o', organization.slug]">
          {{ organization.name }} <small>({{ organization.role }})</small>
        </a>
      }
      <a mat-menu-item routerLink="/organizations/new">Create organization</a>
    </mat-menu>
  `,
  styles: `
    .name {
      display: inline-block;
      max-width: 12rem;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
      vertical-align: bottom;
    }
  `,
})
export class OrganizationSwitcher {
  readonly organizations = input.required<readonly OrganizationSummaryDto[]>();
  readonly current = input.required<OrganizationDto | null>();
}
