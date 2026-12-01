import { Routes } from '@angular/router';
import { uuidRoute } from '../../core/ui/uuid-route';
import { IncidentPage } from './incident-page';
import { IncidentsPage } from './incidents-page';

export const INCIDENT_ROUTES: Routes = [
  { path: '', pathMatch: 'full', component: IncidentsPage, title: 'Incidents · Pingra' },
  { matcher: uuidRoute(), component: IncidentPage, title: 'Incident · Pingra' },
];
