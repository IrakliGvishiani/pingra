import { Routes } from '@angular/router';
import { AboutPage } from './about-page';

/** Lazily loaded feature routes (loaded via loadChildren in app.routes.ts). */
export const ABOUT_ROUTES: Routes = [{ path: '', component: AboutPage, title: 'About · Pingra' }];
