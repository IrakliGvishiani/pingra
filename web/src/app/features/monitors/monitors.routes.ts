import { Routes, UrlMatchResult, UrlSegment } from '@angular/router';
import { MonitorEditPage } from './monitor-edit-page';
import { MonitorPage } from './monitor-page';
import { MonitorsPage } from './monitors-page';

const UUID = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

/** :id, or :id/edit. Only a UUID is an id, so every other path falls through to "not found". */
const monitorId = (suffix?: string) => (segments: UrlSegment[]): UrlMatchResult | null => {
  const [id, action] = segments;
  return segments.length === (suffix ? 2 : 1) && UUID.test(id.path) && action?.path === suffix
    ? { consumed: segments, posParams: { id } }
    : null;
};

export const MONITOR_ROUTES: Routes = [
  { path: '', pathMatch: 'full', component: MonitorsPage, title: 'Monitors · Pingra' },
  { path: 'new', component: MonitorEditPage, title: 'New monitor · Pingra' },
  { matcher: monitorId(), component: MonitorPage, title: 'Monitor · Pingra' },
  { matcher: monitorId('edit'), component: MonitorEditPage, title: 'Edit monitor · Pingra' },
];
