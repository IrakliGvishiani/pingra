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
  | 'delete';

export const ALL_ROLES: readonly Role[] = ['Owner', 'Admin', 'Member', 'Viewer'];

const ADMIN_ACTIONS: readonly OrganizationAction[] = ['view-invitations', 'invite', 'revoke-invitation'];

export function can(role: Role | null, action: OrganizationAction): boolean {
  return role === 'Owner' || (role === 'Admin' && ADMIN_ACTIONS.includes(action));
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
