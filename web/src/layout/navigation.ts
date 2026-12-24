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
  { path: '/b/:branchId/pos', label: 'pos', permission: 'sales.pos.sell' },
  { path: '/b/:branchId/sales', label: 'sales', permission: 'sales.sales.read' },
  { path: '/b/:branchId/returns', label: 'returns', permission: 'sales.sales.read' },
  { path: '/b/:branchId/cash-sessions', label: 'cashSessions', permission: 'sales.cash-sessions.open-close' },
  { path: '/b/:branchId/prescriptions', label: 'prescriptions', permission: 'prescriptions.prescriptions.read' },
  { path: '/b/:branchId/controlled-register', label: 'controlledRegister', permission: 'prescriptions.controlled-register.read' },
  { path: '/catalog/medicines', label: 'medicines', permission: 'catalog.medicines.read' },
  { path: '/patients', label: 'patients', permission: 'patients.profiles.read' },
  { path: '/b/:branchId/procurement/receipts', label: 'goodsReceipts', permission: 'procurement.receipts.read' },
  { path: '/suppliers', label: 'suppliers', permission: 'procurement.suppliers.read' },
  { path: '/notifications', label: 'notifications', permission: 'notifications.read' },
  { path: '/catalog/reference-data/categories', label: 'referenceData', permission: 'catalog.reference-data.manage', group: 'administration' },
  { path: '/settings/users', label: 'users', permission: 'identity.users.read', group: 'administration' },
  { path: '/settings/roles', label: 'roles', permission: 'identity.roles.read', group: 'administration' },
  { path: '/settings/organization', label: 'organization', permission: 'org.organization.read', group: 'administration' },
  { path: '/settings/organization/settings', label: 'organizationSettings', permission: 'settings.organization.manage', group: 'administration' },
  { path: '/settings/branches/:branchId', label: 'branch', permission: 'org.branches.read', group: 'administration' },
  { path: '/settings/branches/:branchId/settings', label: 'branchSettings', permission: 'settings.branch.manage', group: 'administration' },
  { path: '/audit', label: 'audit', permission: 'audit.logs.read', group: 'administration' },
];
