import type { Permission } from '../auth/session';

/** One entry of the main menu; shown only when the user holds the permission. Feature pages add their entry here. */
export interface NavigationItem {
  /** `:branchId` is replaced with the active branch. */
  path: string;
  /** Key in the navigation file. */
  label: string;
  permission?: Permission;
  /** Entries of a group are shown together under its title (a key in the navigation file). */
  group?: (typeof GROUPS)[number];
}

/** In the order of the menu. */
export const GROUPS = ['purchasing', 'stock', 'reports', 'administration'] as const;

export const NAVIGATION: NavigationItem[] = [
  { path: '/', label: 'home' },
  { path: '/b/:branchId/pos', label: 'pos', permission: 'sales.pos.sell' },
  { path: '/b/:branchId/sales', label: 'sales', permission: 'sales.sales.read' },
  { path: '/b/:branchId/returns', label: 'returns', permission: 'sales.sales.read' },
  { path: '/b/:branchId/cash-sessions', label: 'cashSessions', permission: 'sales.cash-sessions.open-close' },
  { path: '/b/:branchId/expenses', label: 'expenses', permission: ['finance.expenses.manage', 'finance.expenses.approve'] },
  { path: '/b/:branchId/prescriptions', label: 'prescriptions', permission: 'prescriptions.prescriptions.read' },
  { path: '/b/:branchId/controlled-register', label: 'controlledRegister', permission: 'prescriptions.controlled-register.read' },
  { path: '/catalog/medicines', label: 'medicines', permission: 'catalog.medicines.read' },
  { path: '/patients', label: 'patients', permission: 'patients.profiles.read' },
  { path: '/notifications', label: 'notifications', permission: 'notifications.read' },
  { path: '/b/:branchId/procurement/suggestions', label: 'purchaseSuggestions', permission: 'procurement.purchase-orders.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/purchase-orders', label: 'purchaseOrders', permission: 'procurement.purchase-orders.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/receipts', label: 'goodsReceipts', permission: 'procurement.receipts.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/supplier-invoices', label: 'supplierInvoices', permission: 'procurement.supplier-invoices.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/supplier-payments', label: 'supplierPayments', permission: 'procurement.supplier-ledger.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/supplier-returns', label: 'supplierReturns', permission: 'procurement.supplier-returns.read', group: 'purchasing' },
  { path: '/suppliers', label: 'suppliers', permission: 'procurement.suppliers.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/supplier-performance', label: 'supplierPerformance', permission: 'procurement.purchase-orders.read', group: 'purchasing' },
  { path: '/b/:branchId/procurement/supplier-prices', label: 'supplierPrices', permission: 'procurement.purchase-orders.read', group: 'purchasing' },
  { path: '/b/:branchId/stock', label: 'stockLevels', permission: 'inventory.stock.read', group: 'stock' },
  { path: '/b/:branchId/stock/batches', label: 'batches', permission: 'inventory.batches.read', group: 'stock' },
  { path: '/b/:branchId/stock/low-stock', label: 'lowStock', permission: 'inventory.stock.read', group: 'stock' },
  { path: '/b/:branchId/stock/reorder-settings', label: 'reorderLevels', permission: 'inventory.reorder-settings.manage', group: 'stock' },
  { path: '/b/:branchId/inventory/adjustments', label: 'stockAdjustments', permission: 'inventory.movements.read', group: 'stock' },
  { path: '/b/:branchId/inventory/write-offs', label: 'writeOffs', permission: 'inventory.write-offs.create', group: 'stock' },
  { path: '/b/:branchId/inventory/stocktakes', label: 'stocktakes', permission: ['inventory.stocktakes.manage', 'inventory.stocktakes.approve'], group: 'stock' },
  { path: '/b/:branchId/inventory/opening-balances', label: 'openingBalances', permission: 'inventory.opening-balances.manage', group: 'stock' },
  { path: '/stock/reconciliation', label: 'reconciliation', permission: 'inventory.reconciliation.read', group: 'stock' },
  { path: '/b/:branchId/reports/sales', label: 'dailySales', permission: 'reports.sales.read', group: 'reports' },
  { path: '/b/:branchId/reports/analysis', label: 'salesAnalysis', permission: 'reports.sales.read', group: 'reports' },
  { path: '/b/:branchId/reports/returns', label: 'returnsReport', permission: 'reports.sales.read', group: 'reports' },
  { path: '/b/:branchId/reports/profit', label: 'grossProfit', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/cash-sessions', label: 'cashDifferences', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/expenses', label: 'expensesReport', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/operating-summary', label: 'operatingSummary', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/tax', label: 'taxSummary', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/purchases', label: 'purchasesReport', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/losses', label: 'losses', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/stock', label: 'stockValue', permission: 'reports.inventory.read', group: 'reports' },
  { path: '/b/:branchId/reports/stock-changes', label: 'rollForward', permission: 'reports.inventory.read', group: 'reports' },
  { path: '/b/:branchId/reports/expiry', label: 'expiringStock', permission: 'reports.inventory.read', group: 'reports' },
  { path: '/b/:branchId/reports/sales-trend', label: 'salesTrend', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/abc', label: 'abcAnalysis', permission: 'reports.finance.read', group: 'reports' },
  { path: '/b/:branchId/reports/slow-moving', label: 'slowMoving', permission: 'reports.inventory.read', group: 'reports' },
  { path: '/b/:branchId/reports/expiry-forecast', label: 'expiryForecast', permission: 'reports.inventory.read', group: 'reports' },
  { path: '/b/:branchId/reports/supplier-aging', label: 'supplierAging', permission: 'procurement.supplier-ledger.read', group: 'reports' },
  { path: '/reports/branches', label: 'branchComparison', permission: 'reports.organization.read', group: 'reports' },
  { path: '/exports', label: 'myFiles', permission: ['reports.export', 'audit.logs.export', 'catalog.medicines.export', 'patients.data.export'], group: 'reports' },
  { path: '/catalog/reference-data/categories', label: 'referenceData', permission: 'catalog.reference-data.manage', group: 'administration' },
  { path: '/settings/users', label: 'users', permission: 'identity.users.read', group: 'administration' },
  { path: '/settings/roles', label: 'roles', permission: 'identity.roles.read', group: 'administration' },
  { path: '/settings/organization', label: 'organization', permission: 'org.organization.read', group: 'administration' },
  { path: '/settings/organization/settings', label: 'organizationSettings', permission: 'settings.organization.manage', group: 'administration' },
  { path: '/settings/branches/:branchId', label: 'branch', permission: 'org.branches.read', group: 'administration' },
  { path: '/settings/branches/:branchId/settings', label: 'branchSettings', permission: 'settings.branch.manage', group: 'administration' },
  { path: '/settings/notification-rules', label: 'notificationRules', permission: 'notifications.rules.manage', group: 'administration' },
  { path: '/settings/operations', label: 'operations', permission: 'settings.operations.read', group: 'administration' },
  { path: '/b/:branchId/reports/figures', label: 'figures', permission: 'reports.projections.manage', group: 'administration' },
  { path: '/audit', label: 'audit', permission: 'audit.logs.read', group: 'administration' },
  { path: '/audit/suspicious', label: 'suspicious', permission: 'audit.reports.read', group: 'administration' },
];
