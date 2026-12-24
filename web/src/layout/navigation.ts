/** One entry of the main menu; shown only when the user holds the permission. Feature pages add their entry here. */
export interface NavigationItem {
  /** `:branchId` is replaced with the active branch. */
  path: string;
  /** Key in the navigation file. */
  label: string;
  permission?: string;
  /** Entries of a group are shown together under its title (a key in the navigation file). */
  group?: 'administration';
}

export const NAVIGATION: NavigationItem[] = [
  { path: '/', label: 'home' },
  { path: '/settings/users', label: 'users', permission: 'identity.users.read', group: 'administration' },
  { path: '/settings/roles', label: 'roles', permission: 'identity.roles.read', group: 'administration' },
];
