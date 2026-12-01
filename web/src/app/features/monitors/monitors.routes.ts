import { Routes } from '@angular/router';
import { uuidRoute } from '../../core/ui/uuid-route';
import { MonitorEditPage } from './monitor-edit-page';
import { MonitorPage } from './monitor-page';
import { MonitorsPage } from './monitors-page';

export const MONITOR_ROUTES: Routes = [
  { path: '', pathMatch: 'full', component: MonitorsPage, title: 'Monitors · Pingra' },
  { path: 'new', component: MonitorEditPage, title: 'New monitor · Pingra' },
  { matcher: uuidRoute(), component: MonitorPage, title: 'Monitor · Pingra' },
  { matcher: uuidRoute('edit'), component: MonitorEditPage, title: 'Edit monitor · Pingra' },
];
