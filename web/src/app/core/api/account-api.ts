import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { ProfileDto } from './models';

/** Registration, links from emails and the own profile. Sessions are the business of AuthService. */
@Injectable({ providedIn: 'root' })
export class AccountApi {
  private readonly api = inject(API_CLIENT);

  register(email: string, password: string, displayName: string): Observable<unknown> {
    return this.api.post('/auth/register', { email, password, displayName });
  }

  confirmEmail(token: string): Observable<unknown> {
    return this.api.post('/auth/confirm-email', { token });
  }

  resendConfirmation(email: string): Observable<unknown> {
    return this.api.post('/auth/resend-confirmation', { email });
  }

  forgotPassword(email: string): Observable<unknown> {
    return this.api.post('/auth/forgot-password', { email });
  }

  resetPassword(token: string, newPassword: string): Observable<unknown> {
    return this.api.post('/auth/reset-password', { token, newPassword });
  }

  profile(): Observable<ProfileDto> {
    return this.api.get('/auth/me');
  }

  updateProfile(displayName: string): Observable<ProfileDto> {
    return this.api.patch('/auth/me', { displayName });
  }

  changePassword(currentPassword: string, newPassword: string): Observable<unknown> {
    return this.api.post('/auth/change-password', { currentPassword, newPassword });
  }
}
