import { Role } from '../api/models';

/**
 * docs/role-matrix.md, for showing or hiding what a role can do. The server decides; this only avoids offering actions
 * that it would refuse.
 */
export type OrganizationAction =
  | 'view-invitations'
  | 'invite'
  | 'revoke-invitation'
  | 'update'
  | 'change-role'
  | 'transfer-ownership'
  | 'delete'
  | 'manage-monitors'
  | 'manage-channels'
  | 'manage-status-pages'
  | 'manage-api-keys'
  | 'run-requests'
  | 'manage-request-history';

export const ALL_ROLES: readonly Role[] = ['Owner', 'Admin', 'Member', 'Viewer'];

const ADMIN_ACTIONS: readonly OrganizationAction[] = [
  'view-invitations',
  'invite',
  'revoke-invitation',
  'manage-monitors',
  'manage-channels',
  'manage-status-pages',
  'manage-api-keys',
  'run-requests',
  'manage-request-history',
];
const MEMBER_ACTIONS: readonly OrganizationAction[] = ['manage-monitors', 'run-requests'];

export function can(role: Role | null, action: OrganizationAction): boolean {
  switch (role) {
    case 'Owner':
      return true;
    case 'Admin':
      return ADMIN_ACTIONS.includes(action);
    case 'Member':
      return MEMBER_ACTIONS.includes(action);
    default:
      return false;
  }
}

export function invitableRoles(role: Role | null): readonly Role[] {
  switch (role) {
    case 'Owner':
      return ['Admin', 'Member', 'Viewer'];
    case 'Admin':
      return ['Member', 'Viewer'];
    default:
      return [];
  }
}

export function canRemove(role: Role | null, target: Role): boolean {
  return role === 'Owner' || (role === 'Admin' && (target === 'Member' || target === 'Viewer'));
}
