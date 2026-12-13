import { Component, computed, inject, signal } from '@angular/core';
import { MatIconButton } from '@angular/material/button';
import { MatListModule } from '@angular/material/list';
import { MatToolbar } from '@angular/material/toolbar';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { ApiError } from '../core/api/api-error';
import { errorMessage } from '../core/api/error-messages';
import { AuthService } from '../core/auth/auth.service';
import { ProfileStore } from '../core/auth/profile.store';
import { CurrentOrganization } from '../core/organizations/current-organization';
import { OrganizationAction, can } from '../core/organizations/permissions';
import { OrganizationsStore } from '../core/organizations/organizations.store';
import { Icon, IconName } from '../core/ui/icon';
import { ThemeService } from '../core/ui/theme.service';
import { ToastService } from '../core/ui/toast.service';
import { Wordmark } from '../core/ui/wordmark';
import { OrganizationSwitcher } from './organization-switcher';
import { UserMenu } from './user-menu';

interface NavItem {
  readonly path: string;
  readonly label: string;
  readonly icon: IconName;
  readonly needs?: OrganizationAction;
}

const NAVIGATION: readonly NavItem[] = [
  { path: 'overview', label: 'Overview', icon: 'overview' },
  { path: 'monitors', label: 'Monitors', icon: 'monitors' },
  { path: 'requests', label: 'Requests', icon: 'requests', needs: 'run-requests' },
  { path: 'incidents', label: 'Incidents', icon: 'incidents' },
  { path: 'channels', label: 'Channels', icon: 'channels' },
  { path: 'status-pages', label: 'Status pages', icon: 'status' },
  { path: 'api-keys', label: 'API keys', icon: 'key', needs: 'manage-api-keys' },
  { path: 'members', label: 'Members', icon: 'members' },
  { path: 'invitations', label: 'Invitations', icon: 'invitations', needs: 'view-invitations' },
  { path: 'settings', label: 'Settings', icon: 'settings', needs: 'update' },
];

@Component({
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    MatToolbar,
    MatIconButton,
    MatListModule,
    Icon,
    Wordmark,
    OrganizationSwitcher,
    UserMenu,
  ],
  template: `
    <a class="skip" href="#content" (click)="skip($event, content)">Skip to content</a>
    <mat-toolbar>
      @if (navigation().length > 0) {
        <button
          matIconButton
          type="button"
          class="toggle"
          aria-label="Navigation"
          aria-controls="sidenav"
          [attr.aria-expanded]="open()"
          (click)="open.set(!open())"
        >
          <app-icon name="menu" />
        </button>
      }
      <a routerLink="/" class="brand"><app-wordmark /></a>
      <app-organization-switcher [organizations]="store.organizations() ?? []" [current]="current.organization()" />
      <span class="spacer"></span>
      <app-user-menu
        [name]="profile.name()"
        [platformAdmin]="platformAdmin()"
        [theme]="theme.theme()"
        (themeSelected)="theme.select($event)"
        (signOut)="signOut()"
      />
    </mat-toolbar>
    <div class="body">
      @if (navigation().length > 0) {
        <nav id="sidenav" aria-label="Organization" [class.open]="open()">
          <mat-nav-list>
            @for (item of navigation(); track item.path) {
              <a
                mat-list-item
                [routerLink]="['/o', slug(), item.path]"
                routerLinkActive
                #link="routerLinkActive"
                [activated]="link.isActive"
                ariaCurrentWhenActive="page"
                (click)="open.set(false)"
              >
                <app-icon matListItemIcon [name]="item.icon" />
                <span matListItemTitle>{{ item.label }}</span>
              </a>
            }
          </mat-nav-list>
        </nav>
      }
      <main id="content" #content tabindex="-1"><router-outlet /></main>
    </div>
  `,
  styleUrl: './shell.scss',
})
export class Shell {
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  protected readonly store = inject(OrganizationsStore);
  protected readonly current = inject(CurrentOrganization);
  protected readonly profile = inject(ProfileStore);
  protected readonly theme = inject(ThemeService);

  protected readonly open = signal(false);
  protected readonly platformAdmin = computed(() => this.auth.claims()?.isPlatformAdmin === true);
  protected readonly slug = computed(() => this.current.organization()?.slug ?? null);
  protected readonly navigation = computed(() =>
    this.current.organization() === null
      ? []
      : NAVIGATION.filter((item) => !item.needs || can(this.current.role(), item.needs)),
  );

  constructor() {
    // Neither blocks the page. Without them the header shows less.
    this.profile.load().subscribe({ error: () => undefined });
    void this.store.ensureLoaded().catch(() => undefined);
  }

  protected skip(event: Event, content: HTMLElement): void {
    event.preventDefault();
    content.focus();
  }

  protected async signOut(): Promise<void> {
    try {
      await this.auth.logout();
    } catch (cause) {
      this.toast.show(`You are still signed in. ${errorMessage(ApiError.from(cause))}`);
    }
  }
}
