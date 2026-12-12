import { inject } from '@angular/core';
import { CanActivateFn, Router, UrlTree } from '@angular/router';
import { AuthService } from './auth.service';

export function unavailableUrl(router: Router, returnUrl: string): UrlTree {
  return router.createUrlTree(['/unavailable'], { queryParams: { returnUrl } });
}

/** Pages for signed-in users. Waits until the session restore has settled before it decides. */
export const authGuard: CanActivateFn = async (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  switch (await auth.whenSessionReady()) {
    case 'signed-in':
      return true;
    case 'unavailable':
      return unavailableUrl(router, state.url);
    case 'signed-out':
      return router.createUrlTree(['/auth/login'], { queryParams: { returnUrl: state.url } });
  }
};

/**
 * The platform admin screen, only for tokens with the platform_admin claim; everyone else is sent home and never sees it.
 * This only hides the screen: the API reads the flag from the database on every admin request.
 */
export const platformAdminGuard: CanActivateFn = async (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  switch (await auth.whenSessionReady()) {
    case 'signed-in':
      return auth.claims()?.isPlatformAdmin === true ? true : router.createUrlTree(['/']);
    case 'unavailable':
      return unavailableUrl(router, state.url);
    case 'signed-out':
      return router.createUrlTree(['/auth/login'], { queryParams: { returnUrl: state.url } });
  }
};

/** Sign-in and registration make no sense for signed-in users. */
export const guestGuard: CanActivateFn = async (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  switch (await auth.whenSessionReady()) {
    case 'signed-in':
      return router.createUrlTree(['/']);
    case 'unavailable':
      return unavailableUrl(router, state.url);
    case 'signed-out':
      return true;
  }
};
