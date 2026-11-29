import { Routes } from '@angular/router';
import { guestGuard } from '../../core/auth/guards';
import { ConfirmEmailPage } from './confirm-email-page';
import { ForgotPasswordPage } from './forgot-password-page';
import { LoginPage } from './login-page';
import { RegisterPage } from './register-page';
import { ResetPasswordPage } from './reset-password-page';

export const AUTH_ROUTES: Routes = [
  { path: 'login', component: LoginPage, canActivate: [guestGuard], title: 'Sign in · Pingra' },
  { path: 'register', component: RegisterPage, canActivate: [guestGuard], title: 'Register · Pingra' },
  { path: 'forgot-password', component: ForgotPasswordPage, canActivate: [guestGuard], title: 'Forgot password · Pingra' },
  // Links from emails work whether or not someone is signed in.
  { path: 'confirm-email', component: ConfirmEmailPage, title: 'Confirm email · Pingra' },
  { path: 'reset-password', component: ResetPasswordPage, title: 'Reset password · Pingra' },
  { path: '', pathMatch: 'full', redirectTo: 'login' },
];
