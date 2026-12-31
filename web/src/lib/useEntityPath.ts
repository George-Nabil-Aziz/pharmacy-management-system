import { holds, useActiveBranch, useSession, type Permission } from '../auth/session';

/** Pages of single records by the entity type the server uses. Each new detail page adds its entry. */
const PAGES: Record<string, { permission: Permission; path: (id: string, branchId: string) => string }> = {
  User: { permission: 'identity.users.read', path: (id) => `/settings/users/${id}` },
  Branch: { permission: 'org.branches.read', path: (id) => `/settings/branches/${id}` },
  Organization: { permission: 'org.organization.read', path: () => '/settings/organization' },
  Medicine: { permission: 'catalog.medicines.read', path: (id) => `/catalog/medicines/${id}` },
  Batch: { permission: 'inventory.batches.read', path: (id, branchId) => `/b/${branchId}/stock/batches/${id}` },
  ReconciliationRun: { permission: 'inventory.reconciliation.read', path: (id) => `/stock/reconciliation/${id}` },
  Supplier: { permission: 'procurement.suppliers.read', path: (id) => `/suppliers/${id}` },
  PurchaseOrder: { permission: 'procurement.purchase-orders.read', path: (id, branchId) => `/b/${branchId}/procurement/purchase-orders/${id}` },
  GoodsReceipt: { permission: 'procurement.receipts.read', path: (id, branchId) => `/b/${branchId}/procurement/receipts/${id}` },
  SupplierReturn: { permission: 'procurement.supplier-returns.read', path: (id, branchId) => `/b/${branchId}/procurement/supplier-returns/${id}` },
  SupplierInvoice: { permission: 'procurement.supplier-invoices.read', path: (id, branchId) => `/b/${branchId}/procurement/supplier-invoices/${id}` },
  SupplierPayment: { permission: 'procurement.supplier-ledger.read', path: (id, branchId) => `/b/${branchId}/procurement/supplier-payments/${id}` },
  StockAdjustment: { permission: 'inventory.movements.read', path: (id, branchId) => `/b/${branchId}/inventory/adjustments/${id}` },
  WriteOff: { permission: 'inventory.write-offs.create', path: (id, branchId) => `/b/${branchId}/inventory/write-offs/${id}` },
  OpeningBalance: { permission: 'inventory.opening-balances.manage', path: (id, branchId) => `/b/${branchId}/inventory/opening-balances/${id}` },
  Stocktake: { permission: ['inventory.stocktakes.manage', 'inventory.stocktakes.approve'], path: (id, branchId) => `/b/${branchId}/inventory/stocktakes/${id}` },
  Patient: { permission: 'patients.profiles.read', path: (id) => `/patients/${id}` },
  Prescription: { permission: 'prescriptions.prescriptions.read', path: (id, branchId) => `/b/${branchId}/prescriptions/${id}` },
  Prescriber: { permission: 'prescriptions.prescriptions.read', path: () => '/prescribers' },
  Sale: { permission: 'sales.sales.read', path: (id, branchId) => `/b/${branchId}/sales/${id}` },
  SalesReturn: { permission: 'sales.sales.read', path: (id, branchId) => `/b/${branchId}/returns/${id}` },
  CashSession: { permission: 'sales.cash-sessions.open-close', path: (id, branchId) => `/b/${branchId}/cash-sessions/${id}` },
  Expense: { permission: ['finance.expenses.manage', 'finance.expenses.approve'], path: (id, branchId) => `/b/${branchId}/expenses/${id}` },
  ExpenseCategory: { permission: 'finance.expenses.manage', path: () => '/expense-categories' },
  DailySummary: { permission: 'reports.projections.manage', path: (id) => `/b/${id}/reports/figures` },
  AuditChainVerification: { permission: 'audit.chain.verify', path: () => '/audit/chain' },
  SuspiciousActivityRun: { permission: 'audit.reports.read', path: () => '/audit/suspicious' },
  BackgroundJob: { permission: 'settings.operations.read', path: () => '/settings/operations' },
  RestoreDrill: { permission: 'settings.operations.read', path: () => '/settings/operations' },
  Role: { permission: 'identity.roles.read', path: (id) => `/settings/roles?role=${id}` },
  NotificationDigest: { permission: 'notifications.read', path: (id) => `/notifications?digest=${id}` },
  FileExport: { permission: 'notifications.read', path: () => '/exports' },
  TaxCategory: { permission: 'catalog.medicines.read', path: () => '/catalog/reference-data/tax-categories' },
};

/** The page of a record; null when there is none or the user may not open it. Without `branchId` it is one of the active branch. */
export function useEntityPath(): (entity: { type: string; id: string } | null, branchId?: string | null) => string | null {
  const permissions = useSession((s) => s.me?.permissions);
  const activeBranch = useActiveBranch();
  return (entity, branchId) => {
    const page = entity && PAGES[entity.type];
    return page && holds(permissions ?? [], page.permission) ? page.path(entity.id, branchId ?? activeBranch?.id ?? '') : null;
  };
}
