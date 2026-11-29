import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { ApiError } from '../api/api-error';
import { AuthService } from '../auth/auth.service';
import { unavailableUrl } from '../auth/guards';
import { PendingInvitation } from '../invitations/pending-invitation';
import { LOCAL_STORAGE } from '../platform/tokens';
import { CurrentOrganization } from './current-organization';
import { OrganizationsStore } from './organizations.store';

const LAST_SLUG = 'pingra.last-organization';

/** Turns /o/:slug into the selected organization. Runs after authGuard and waits for the session on its own, too. */
export const organizationGuard: CanActivateFn = async (route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const store = inject(OrganizationsStore);
  const current = inject(CurrentOrganization);
  const storage = inject(LOCAL_STORAGE);
  const slug = route.paramMap.get('slug') ?? '';

  const status = await auth.whenSessionReady();
  if (status !== 'signed-in') {
    return status === 'unavailable'
      ? unavailableUrl(router, state.url)
      : router.createUrlTree(['/auth/login'], { queryParams: { returnUrl: state.url } });
  }

  try {
    const summary = await store.resolve(slug);
    if (summary !== null) {
      await current.select(summary.id);
      storage.setItem(LAST_SLUG, slug);
      return true;
    }
  } catch (error) {
    if (!auth.isAuthenticated()) {
      return false; // The session ended meanwhile, and SessionEndHandler already navigates.
    }
    if (!(error instanceof ApiError) || error.status !== 404) {
      return unavailableUrl(router, state.url);
    }
    await store.refresh().catch(() => undefined);
  }

  current.clear();
  return router.createUrlTree(['/organizations/gone']);
};

/** The start page leads to a pending invitation, to the last organization, or to the creation of the first one. */
export const homeGuard: CanActivateFn = async (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const store = inject(OrganizationsStore);
  const invitation = inject(PendingInvitation);
  const storage = inject(LOCAL_STORAGE);

  const status = await auth.whenSessionReady();
  if (status !== 'signed-in') {
    return status === 'unavailable' ? unavailableUrl(router, state.url) : router.createUrlTree(['/auth/login']);
  }
  if (invitation.token() !== null) {
    return router.createUrlTree(['/invitations/accept']);
  }

  try {
    const list = await store.ensureLoaded();
    const last = storage.getItem(LAST_SLUG);
    const target = list.find((o) => o.slug === last) ?? list.at(0);
    return target ? router.createUrlTree(['/o', target.slug]) : router.createUrlTree(['/organizations/new']);
  } catch {
    return auth.isAuthenticated() ? unavailableUrl(router, state.url) : false;
  }
};
