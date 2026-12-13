import { Routes } from '@angular/router';
import { InvitationsPage } from './invitations-page';
import { MembersPage } from './members-page';
import { OverviewPage } from './overview-page';
import { SettingsPage } from './settings-page';

export const ORGANIZATION_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'overview' },
  { path: 'overview', component: OverviewPage, title: 'Overview · Pingra' },
  { path: 'monitors', loadChildren: () => import('../monitors/monitors.routes').then((m) => m.MONITOR_ROUTES) },
  { path: 'incidents', loadChildren: () => import('../incidents/incidents.routes').then((m) => m.INCIDENT_ROUTES) },
  { path: 'channels', loadChildren: () => import('../channels/channels.routes').then((m) => m.CHANNEL_ROUTES) },
  {
    path: 'status-pages',
    loadComponent: () => import('../status-pages/status-pages-page').then((m) => m.StatusPagesPage),
    title: 'Status pages · Pingra',
  },
  {
    path: 'requests',
    loadComponent: () => import('../requests/requests-page').then((m) => m.RequestsPage),
    title: 'Requests · Pingra',
  },
  {
    path: 'api-keys',
    loadComponent: () => import('../api-keys/api-keys-page').then((m) => m.ApiKeysPage),
    title: 'API keys · Pingra',
  },
  { path: 'members', component: MembersPage, title: 'Members · Pingra' },
  { path: 'invitations', component: InvitationsPage, title: 'Invitations · Pingra' },
  { path: 'settings', component: SettingsPage, title: 'Settings · Pingra' },
];
