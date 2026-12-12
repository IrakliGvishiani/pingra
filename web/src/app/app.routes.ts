import { Routes } from '@angular/router';
import { authGuard, platformAdminGuard } from './core/auth/guards';
import { homeGuard, organizationGuard } from './core/organizations/organization.guards';

export const routes: Routes = [
  // homeGuard always redirects, so the page is never shown.
  { path: '', pathMatch: 'full', canActivate: [homeGuard], children: [] },
  {
    path: '',
    loadComponent: () => import('./layout/public-layout').then((m) => m.PublicLayout),
    children: [
      { path: 'auth', loadChildren: () => import('./features/auth/auth.routes').then((m) => m.AUTH_ROUTES) },
      {
        path: 'invitations/accept',
        loadComponent: () => import('./features/invitations/accept-page').then((m) => m.AcceptPage),
        title: 'Invitation · Pingra',
      },
      {
        path: 'unavailable',
        loadComponent: () => import('./features/status/unavailable-page').then((m) => m.UnavailablePage),
        title: 'Not reachable · Pingra',
      },
      { path: 'about', loadChildren: () => import('./features/about/about.routes').then((m) => m.ABOUT_ROUTES) },
      {
        path: 'api-status',
        loadComponent: () => import('./features/home/home-page').then((m) => m.HomePage),
        title: 'API status · Pingra',
      },
    ],
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      {
        path: 'profile',
        loadComponent: () => import('./features/profile/profile-page').then((m) => m.ProfilePage),
        title: 'Profile · Pingra',
      },
      {
        // Hidden for everyone without the flag; the API checks it again on every request (docs/role-matrix.md).
        path: 'admin',
        canActivate: [platformAdminGuard],
        loadComponent: () => import('./features/admin/admin-page').then((m) => m.AdminPage),
        title: 'Platform admin · Pingra',
      },
      {
        path: 'organizations/new',
        loadComponent: () => import('./features/organizations/create-page').then((m) => m.CreatePage),
        title: 'New organization · Pingra',
      },
      {
        path: 'organizations/gone',
        loadComponent: () => import('./features/organizations/gone-page').then((m) => m.GonePage),
        title: 'Not available · Pingra',
      },
      {
        path: 'o/:slug',
        canActivate: [organizationGuard],
        loadChildren: () => import('./features/organization/organization.routes').then((m) => m.ORGANIZATION_ROUTES),
      },
    ],
  },
  {
    // A public page of its own: no shell, no guard, no session (app.config.ts).
    path: 'status/:slug',
    loadComponent: () => import('./features/public-status/public-status-page').then((m) => m.PublicStatusPage),
    title: 'Status',
  },
  {
    path: '**',
    loadComponent: () => import('./features/status/not-found-page').then((m) => m.NotFoundPage),
    title: 'Not found · Pingra',
  },
];
