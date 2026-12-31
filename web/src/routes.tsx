import type { ReactNode } from 'react';
import { Navigate, type RouteObject } from 'react-router';
import { Allowed, SignedIn, SignedOut } from './auth/guards';
import type { Permission } from './auth/session';
import { AppLayout } from './layout/AppLayout';
import { RouteError } from './layout/RouteError';
import { lazyPage } from './lib/lazyPage';
import { HomePage } from './pages/home/HomePage';

// Every page is its own file in the build, loaded when it is first opened.
const LoginPage = lazyPage(() => import('./pages/auth/LoginPage'), 'LoginPage');
const ForgotPasswordPage = lazyPage(() => import('./pages/auth/ForgotPasswordPage'), 'ForgotPasswordPage');
const ConfirmEmailPage = lazyPage(() => import('./pages/auth/ConfirmEmailPage'), 'ConfirmEmailPage');
const SetPasswordPage = lazyPage(() => import('./pages/auth/SetPasswordPage'), 'SetPasswordPage');
const ChangePasswordPage = lazyPage(() => import('./pages/auth/ChangePasswordPage'), 'ChangePasswordPage');
const TwoStepPage = lazyPage(() => import('./pages/auth/TwoStepPage'), 'TwoStepPage');
const UsersPage = lazyPage(() => import('./pages/users/UsersPage'), 'UsersPage');
const NewUserPage = lazyPage(() => import('./pages/users/NewUserPage'), 'NewUserPage');
const UserPage = lazyPage(() => import('./pages/users/UserPage'), 'UserPage');
const RolesPage = lazyPage(() => import('./pages/users/RolesPage'), 'RolesPage');
const NewRolePage = lazyPage(() => import('./pages/users/RoleFormPage'), 'NewRolePage');
const EditRolePage = lazyPage(() => import('./pages/users/RoleFormPage'), 'EditRolePage');
const AccountPage = lazyPage(() => import('./pages/account/AccountPage'), 'AccountPage');
const OrganizationPage = lazyPage(() => import('./pages/organization/OrganizationPage'), 'OrganizationPage');
const BranchPage = lazyPage(() => import('./pages/organization/BranchPage'), 'BranchPage');
const OrganizationSettingsPage = lazyPage(() => import('./pages/settings/SettingsPages'), 'OrganizationSettingsPage');
const BranchSettingsPage = lazyPage(() => import('./pages/settings/SettingsPages'), 'BranchSettingsPage');
const AuditPage = lazyPage(() => import('./pages/audit/AuditPage'), 'AuditPage');
const NotificationsPage = lazyPage(() => import('./pages/notifications/NotificationsPage'), 'NotificationsPage');
const OperationsPage = lazyPage(() => import('./pages/operations/OperationsPage'), 'OperationsPage');
const RulesPage = lazyPage(() => import('./pages/notifications/RulesPage'), 'RulesPage');
const MedicinesPage = lazyPage(() => import('./pages/catalog/MedicinesPage'), 'MedicinesPage');
const NewMedicinePage = lazyPage(() => import('./pages/catalog/NewMedicinePage'), 'NewMedicinePage');
const MedicinePage = lazyPage(() => import('./pages/catalog/MedicinePage'), 'MedicinePage');
const EditMedicinePage = lazyPage(() => import('./pages/catalog/EditMedicinePage'), 'EditMedicinePage');
const MedicineImportPage = lazyPage(() => import('./pages/catalog/MedicineImportPage'), 'MedicineImportPage');
const ShelfLabelsPage = lazyPage(() => import('./pages/catalog/ShelfLabelsPage'), 'ShelfLabelsPage');
const ReferenceDataPage = lazyPage(() => import('./pages/catalog/ReferenceDataPage'), 'ReferenceDataPage');
const SuppliersPage = lazyPage(() => import('./pages/suppliers/SuppliersPage'), 'SuppliersPage');
const NewSupplierPage = lazyPage(() => import('./pages/suppliers/SupplierForm'), 'NewSupplierPage');
const EditSupplierPage = lazyPage(() => import('./pages/suppliers/SupplierForm'), 'EditSupplierPage');
const SupplierPage = lazyPage(() => import('./pages/suppliers/SupplierPage'), 'SupplierPage');
const ReceiptsPage = lazyPage(() => import('./pages/receipts/ReceiptsPage'), 'ReceiptsPage');
const ReceiptPage = lazyPage(() => import('./pages/receipts/ReceiptPage'), 'ReceiptPage');
const OrdersPage = lazyPage(() => import('./pages/purchase-orders/OrdersPage'), 'OrdersPage');
const OrderPage = lazyPage(() => import('./pages/purchase-orders/OrderPage'), 'OrderPage');
const SuggestionsPage = lazyPage(() => import('./pages/purchasing/SuggestionsPage'), 'SuggestionsPage');
const PerformancePage = lazyPage(() => import('./pages/purchasing/PerformancePage'), 'PerformancePage');
const PricesPage = lazyPage(() => import('./pages/purchasing/PricesPage'), 'PricesPage');
const SupplierReturnsPage = lazyPage(() => import('./pages/supplier-returns/SupplierReturnsPage'), 'SupplierReturnsPage');
const SupplierReturnPage = lazyPage(() => import('./pages/supplier-returns/SupplierReturnPage'), 'SupplierReturnPage');
const PurchaseHistoryPage = lazyPage(() => import('./pages/receipts/PurchaseHistoryPage'), 'PurchaseHistoryPage');
const InvoicesPage = lazyPage(() => import('./pages/supplier-invoices/InvoicesPage'), 'InvoicesPage');
const InvoicePage = lazyPage(() => import('./pages/supplier-invoices/InvoicePage'), 'InvoicePage');
const PaymentsPage = lazyPage(() => import('./pages/supplier-payments/PaymentsPage'), 'PaymentsPage');
const NewPaymentPage = lazyPage(() => import('./pages/supplier-payments/NewPaymentPage'), 'NewPaymentPage');
const PaymentPage = lazyPage(() => import('./pages/supplier-payments/PaymentPage'), 'PaymentPage');
const DocumentsPage = lazyPage(() => import('./pages/stock-documents/DocumentsPage'), 'DocumentsPage');
const DocumentPage = lazyPage(() => import('./pages/stock-documents/DocumentPage'), 'DocumentPage');
const ImportPage = lazyPage(() => import('./pages/stock-documents/ImportPage'), 'ImportPage');
const PatientsPage = lazyPage(() => import('./pages/patients/PatientsPage'), 'PatientsPage');
const NewPatientPage = lazyPage(() => import('./pages/patients/PatientForm'), 'NewPatientPage');
const EditPatientPage = lazyPage(() => import('./pages/patients/PatientForm'), 'EditPatientPage');
const DuplicatesPage = lazyPage(() => import('./pages/patients/DuplicatesPage'), 'DuplicatesPage');
const MergePage = lazyPage(() => import('./pages/patients/MergePage'), 'MergePage');
const PatientPage = lazyPage(() => import('./pages/patients/PatientPage'), 'PatientPage');
const PrescriptionsPage = lazyPage(() => import('./pages/prescriptions/PrescriptionsPage'), 'PrescriptionsPage');
const NewPrescriptionPage = lazyPage(() => import('./pages/prescriptions/NewPrescriptionPage'), 'NewPrescriptionPage');
const PrescriptionPage = lazyPage(() => import('./pages/prescriptions/PrescriptionPage'), 'PrescriptionPage');
const VerifyPrescriptionPage = lazyPage(() => import('./pages/prescriptions/VerifyPrescriptionPage'), 'VerifyPrescriptionPage');
const RegisterPage = lazyPage(() => import('./pages/prescriptions/RegisterPage'), 'RegisterPage');
const PrescribersPage = lazyPage(() => import('./pages/prescriptions/PrescribersPage'), 'PrescribersPage');
const ActivityPage = lazyPage(() => import('./pages/audit/ActivityPage'), 'ActivityPage');
const SuspiciousActivityPage = lazyPage(() => import('./pages/audit/SuspiciousActivityPage'), 'SuspiciousActivityPage');
const ChainPage = lazyPage(() => import('./pages/audit/ChainPage'), 'ChainPage');
const PosPage = lazyPage(() => import('./pages/pos/PosPage'), 'PosPage');
const SalesPage = lazyPage(() => import('./pages/sales/SalesPage'), 'SalesPage');
const DoseLabelsPage = lazyPage(() => import('./pages/sales/DoseLabelsPage'), 'DoseLabelsPage');
const SalePage = lazyPage(() => import('./pages/sales/SalePage'), 'SalePage');
const NewReturnPage = lazyPage(() => import('./pages/returns/NewReturnPage'), 'NewReturnPage');
const ReturnsPage = lazyPage(() => import('./pages/returns/ReturnsPage'), 'ReturnsPage');
const ReturnPage = lazyPage(() => import('./pages/returns/ReturnPage'), 'ReturnPage');
const InspectionPage = lazyPage(() => import('./pages/returns/InspectionPage'), 'InspectionPage');
const CashSessionsPage = lazyPage(() => import('./pages/cash/CashSessionsPage'), 'CashSessionsPage');
const CashSessionPage = lazyPage(() => import('./pages/cash/CashSessionPage'), 'CashSessionPage');
const CloseSessionPage = lazyPage(() => import('./pages/cash/CloseSessionPage'), 'CloseSessionPage');
const StocktakesPage = lazyPage(() => import('./pages/stocktakes/StocktakesPage'), 'StocktakesPage');
const NewStocktakePage = lazyPage(() => import('./pages/stocktakes/NewStocktakePage'), 'NewStocktakePage');
const StocktakePage = lazyPage(() => import('./pages/stocktakes/StocktakePage'), 'StocktakePage');
const StockPage = lazyPage(() => import('./pages/stock/StockPage'), 'StockPage');
const StockCardPage = lazyPage(() => import('./pages/stock/StockCardPage'), 'StockCardPage');
const BatchesPage = lazyPage(() => import('./pages/stock/BatchesPage'), 'BatchesPage');
const BatchPage = lazyPage(() => import('./pages/stock/BatchPage'), 'BatchPage');
const LowStockPage = lazyPage(() => import('./pages/stock/LowStockPage'), 'LowStockPage');
const ReorderPage = lazyPage(() => import('./pages/stock/ReorderPage'), 'ReorderPage');
const ReconciliationPage = lazyPage(() => import('./pages/stock/ReconciliationPage'), 'ReconciliationPage');
const FindingsPage = lazyPage(() => import('./pages/stock/FindingsPage'), 'FindingsPage');
const DailySalesPage = lazyPage(() => import('./pages/reports/DailySalesPage'), 'DailySalesPage');
const ProfitPage = lazyPage(() => import('./pages/reports/ProfitPage'), 'ProfitPage');
const CashDifferencesPage = lazyPage(() => import('./pages/reports/CashDifferencesPage'), 'CashDifferencesPage');
const ClosedSessionPage = lazyPage(() => import('./pages/reports/ClosedSessionPage'), 'ClosedSessionPage');
const StockValuePage = lazyPage(() => import('./pages/reports/StockValuePage'), 'StockValuePage');
const ExpiringStockPage = lazyPage(() => import('./pages/reports/ExpiringStockPage'), 'ExpiringStockPage');
const SupplierAgingPage = lazyPage(() => import('./pages/reports/SupplierAgingPage'), 'SupplierAgingPage');
const ExpensesPage = lazyPage(() => import('./pages/expenses/ExpensesPage'), 'ExpensesPage');
const NewExpensePage = lazyPage(() => import('./pages/expenses/NewExpensePage'), 'NewExpensePage');
const ExpensePage = lazyPage(() => import('./pages/expenses/ExpensePage'), 'ExpensePage');
const ExpenseCategoriesPage = lazyPage(() => import('./pages/expenses/ExpenseCategoriesPage'), 'ExpenseCategoriesPage');
const ExpensesReportPage = lazyPage(() => import('./pages/reports/ExpensesReportPage'), 'ExpensesReportPage');
const FiguresPage = lazyPage(() => import('./pages/reports/FiguresPage'), 'FiguresPage');
const SalesAnalysisPage = lazyPage(() => import('./pages/reports/SalesAnalysisPage'), 'SalesAnalysisPage');
const ReturnsReportPage = lazyPage(() => import('./pages/reports/ReturnsReportPage'), 'ReturnsReportPage');
const AbcPage = lazyPage(() => import('./pages/reports/AbcPage'), 'AbcPage');
const SalesTrendPage = lazyPage(() => import('./pages/reports/SalesTrendPage'), 'SalesTrendPage');
const SlowMovingPage = lazyPage(() => import('./pages/reports/SlowMovingPage'), 'SlowMovingPage');
const ExpiryForecastPage = lazyPage(() => import('./pages/reports/ExpiryForecastPage'), 'ExpiryForecastPage');
const OperatingSummaryPage = lazyPage(() => import('./pages/reports/OperatingSummaryPage'), 'OperatingSummaryPage');
const TaxSummaryPage = lazyPage(() => import('./pages/reports/TaxSummaryPage'), 'TaxSummaryPage');
const PurchasesReportPage = lazyPage(() => import('./pages/reports/PurchasesReportPage'), 'PurchasesReportPage');
const LossesPage = lazyPage(() => import('./pages/reports/LossesPage'), 'LossesPage');
const RollForwardPage = lazyPage(() => import('./pages/reports/RollForwardPage'), 'RollForwardPage');
const BranchComparisonPage = lazyPage(() => import('./pages/reports/BranchComparisonPage'), 'BranchComparisonPage');
const ExportsPage = lazyPage(() => import('./pages/exports/ExportsPage'), 'ExportsPage');

/** A page for users with one permission. */
const only = (permission: Permission, path: string, element: ReactNode): RouteObject => ({ element: <Allowed permission={permission} />, children: [{ path, element }] });

export const routes: RouteObject[] = [
  {
    errorElement: <RouteError />,
    children: [
      {
        element: <SignedOut />,
        children: [
          { path: '/login', element: <LoginPage /> },
          { path: '/forgot-password', element: <ForgotPasswordPage /> },
          { path: '/reset-password', element: <SetPasswordPage kind="reset" /> },
          { path: '/accept-invitation', element: <SetPasswordPage kind="invitation" /> },
        ],
      },
      { path: '/confirm-email', element: <ConfirmEmailPage /> },
      {
        element: <SignedIn />,
        children: [
          { path: '/change-password', element: <ChangePasswordPage /> },
          { path: '/two-step', element: <TwoStepPage /> },
          {
            element: <AppLayout />,
            children: [
              { path: '/', element: <HomePage /> },
              { path: '/settings/account', element: <AccountPage /> },
              { path: '/exports', element: <ExportsPage /> },
              only('catalog.medicines.read', '/catalog/medicines', <MedicinesPage />),
              only('catalog.medicines.create', '/catalog/medicines/new', <NewMedicinePage />),
              only('catalog.medicines.import', '/catalog/medicines/import', <MedicineImportPage />),
              only('catalog.medicines.read', '/catalog/medicines/:medicineId', <MedicinePage />),
              only('catalog.medicines.update', '/catalog/medicines/:medicineId/edit', <EditMedicinePage />),
              only('catalog.medicines.read', '/b/:branchId/catalog/shelf-labels', <ShelfLabelsPage />),
              only('catalog.medicines.read', '/catalog/reference-data/:list', <ReferenceDataPage />),
              only('procurement.suppliers.read', '/suppliers', <SuppliersPage />),
              only('procurement.suppliers.manage', '/suppliers/new', <NewSupplierPage />),
              only('procurement.suppliers.read', '/suppliers/:supplierId', <SupplierPage />),
              only('procurement.suppliers.manage', '/suppliers/:supplierId/edit', <EditSupplierPage />),
              only('procurement.receipts.read', '/b/:branchId/procurement/receipts', <ReceiptsPage />),
              only('procurement.receipts.read', '/b/:branchId/procurement/receipts/:receiptId', <ReceiptPage />),
              only('procurement.purchase-orders.read', '/b/:branchId/procurement/purchase-orders', <OrdersPage />),
              only('procurement.purchase-orders.read', '/b/:branchId/procurement/purchase-orders/:orderId', <OrderPage />),
              only('procurement.purchase-orders.read', '/b/:branchId/procurement/suggestions', <SuggestionsPage />),
              only('procurement.purchase-orders.read', '/b/:branchId/procurement/supplier-performance', <PerformancePage />),
              only('procurement.purchase-orders.read', '/b/:branchId/procurement/supplier-prices', <PricesPage />),
              only('procurement.receipts.read', '/b/:branchId/procurement/purchase-history', <PurchaseHistoryPage />),
              only('procurement.supplier-returns.read', '/b/:branchId/procurement/supplier-returns', <SupplierReturnsPage />),
              only('procurement.supplier-returns.read', '/b/:branchId/procurement/supplier-returns/:returnId', <SupplierReturnPage />),
              only('procurement.supplier-invoices.read', '/b/:branchId/procurement/supplier-invoices', <InvoicesPage />),
              only('procurement.supplier-invoices.read', '/b/:branchId/procurement/supplier-invoices/:invoiceId', <InvoicePage />),
              only('procurement.supplier-ledger.read', '/b/:branchId/procurement/supplier-payments', <PaymentsPage />),
              only('procurement.supplier-payments.create', '/b/:branchId/procurement/supplier-payments/new', <NewPaymentPage />),
              only('procurement.supplier-ledger.read', '/b/:branchId/procurement/supplier-payments/:paymentId', <PaymentPage />),
              only('inventory.opening-balances.manage', '/b/:branchId/inventory/opening-balances', <DocumentsPage key="openingBalances" kind="openingBalances" />),
              only('inventory.opening-balances.manage', '/b/:branchId/inventory/opening-balances/import', <ImportPage />),
              only('inventory.opening-balances.manage', '/b/:branchId/inventory/opening-balances/:documentId', <DocumentPage key="openingBalances" kind="openingBalances" />),
              only('inventory.movements.read', '/b/:branchId/inventory/adjustments', <DocumentsPage key="adjustments" kind="adjustments" />),
              only('inventory.movements.read', '/b/:branchId/inventory/adjustments/:documentId', <DocumentPage key="adjustments" kind="adjustments" />),
              only('inventory.write-offs.create', '/b/:branchId/inventory/write-offs', <DocumentsPage key="writeOffs" kind="writeOffs" />),
              only('inventory.write-offs.create', '/b/:branchId/inventory/write-offs/:documentId', <DocumentPage key="writeOffs" kind="writeOffs" />),
              only(['inventory.stocktakes.manage', 'inventory.stocktakes.approve'], '/b/:branchId/inventory/stocktakes', <StocktakesPage />),
              only('inventory.stocktakes.manage', '/b/:branchId/inventory/stocktakes/new', <NewStocktakePage />),
              only(['inventory.stocktakes.manage', 'inventory.stocktakes.approve'], '/b/:branchId/inventory/stocktakes/:stocktakeId', <StocktakePage />),
              only('patients.profiles.read', '/patients', <PatientsPage />),
              only('patients.profiles.manage', '/patients/new', <NewPatientPage />),
              only('patients.profiles.merge', '/patients/duplicates', <DuplicatesPage />),
              only('patients.profiles.merge', '/patients/:patientId/merge', <MergePage />),
              only('patients.profiles.read', '/patients/:patientId', <PatientPage />),
              only('patients.profiles.manage', '/patients/:patientId/edit', <EditPatientPage />),
              only('prescriptions.prescriptions.read', '/b/:branchId/prescriptions', <PrescriptionsPage />),
              only('prescriptions.prescriptions.create', '/b/:branchId/prescriptions/new', <NewPrescriptionPage />),
              only('prescriptions.prescriptions.read', '/b/:branchId/prescriptions/:prescriptionId', <PrescriptionPage />),
              only('prescriptions.prescriptions.verify', '/b/:branchId/prescriptions/:prescriptionId/verify', <VerifyPrescriptionPage />),
              only('prescriptions.prescriptions.read', '/prescribers', <PrescribersPage />),
              only('prescriptions.controlled-register.read', '/b/:branchId/controlled-register', <RegisterPage />),
              only('sales.pos.sell', '/b/:branchId/pos', <PosPage />),
              only('sales.sales.read', '/b/:branchId/sales', <SalesPage />),
              only('sales.sales.read', '/b/:branchId/sales/:saleId', <SalePage />),
              only('prescriptions.prescriptions.read', '/b/:branchId/sales/:saleId/labels', <DoseLabelsPage />),
              only('sales.returns.create', '/b/:branchId/sales/:saleId/return', <NewReturnPage />),
              only('sales.sales.read', '/b/:branchId/returns', <ReturnsPage />),
              only('sales.returns.inspect', '/b/:branchId/returns/inspection', <InspectionPage />),
              only('sales.sales.read', '/b/:branchId/returns/:returnId', <ReturnPage />),
              only('sales.cash-sessions.open-close', '/b/:branchId/cash-sessions', <CashSessionsPage />),
              only('sales.cash-sessions.open-close', '/b/:branchId/cash-sessions/:sessionId', <CashSessionPage />),
              only('sales.cash-sessions.open-close', '/b/:branchId/cash-sessions/:sessionId/close', <CloseSessionPage />),
              only('inventory.stock.read', '/b/:branchId/stock', <StockPage />),
              only('inventory.movements.read', '/b/:branchId/stock/medicines/:medicineId', <StockCardPage />),
              only('inventory.batches.read', '/b/:branchId/stock/batches', <BatchesPage />),
              only('inventory.batches.read', '/b/:branchId/stock/batches/:batchId', <BatchPage />),
              only('inventory.stock.read', '/b/:branchId/stock/low-stock', <LowStockPage />),
              only('inventory.stock.read', '/b/:branchId/stock/reorder-settings', <ReorderPage />),
              only('inventory.reconciliation.read', '/stock/reconciliation', <ReconciliationPage />),
              only('inventory.reconciliation.read', '/stock/reconciliation/:runId', <FindingsPage />),
              only('reports.sales.read', '/b/:branchId/reports/sales', <DailySalesPage />),
              only('reports.finance.read', '/b/:branchId/reports/profit', <ProfitPage />),
              only('reports.finance.read', '/b/:branchId/reports/cash-sessions', <CashDifferencesPage />),
              only('reports.finance.read', '/b/:branchId/reports/cash-sessions/:sessionId', <ClosedSessionPage />),
              only('reports.sales.read', '/b/:branchId/reports/analysis', <SalesAnalysisPage />),
              only('reports.sales.read', '/b/:branchId/reports/returns', <ReturnsReportPage />),
              only('reports.finance.read', '/b/:branchId/reports/abc', <AbcPage />),
              only('reports.finance.read', '/b/:branchId/reports/sales-trend', <SalesTrendPage />),
              only('reports.inventory.read', '/b/:branchId/reports/slow-moving', <SlowMovingPage />),
              only('reports.inventory.read', '/b/:branchId/reports/expiry-forecast', <ExpiryForecastPage />),
              only('reports.finance.read', '/b/:branchId/reports/operating-summary', <OperatingSummaryPage />),
              only('reports.finance.read', '/b/:branchId/reports/tax', <TaxSummaryPage />),
              only('reports.finance.read', '/b/:branchId/reports/purchases', <PurchasesReportPage />),
              only('reports.finance.read', '/b/:branchId/reports/losses', <LossesPage />),
              only('reports.inventory.read', '/b/:branchId/reports/stock-changes', <RollForwardPage />),
              only('reports.organization.read', '/reports/branches', <BranchComparisonPage />),
              only('reports.projections.manage', '/b/:branchId/reports/figures', <FiguresPage />),
              only('reports.finance.read', '/b/:branchId/reports/expenses', <ExpensesReportPage />),
              only(['finance.expenses.manage', 'finance.expenses.approve'], '/b/:branchId/expenses', <ExpensesPage />),
              only('finance.expenses.manage', '/b/:branchId/expenses/new', <NewExpensePage />),
              only(['finance.expenses.manage', 'finance.expenses.approve'], '/b/:branchId/expenses/:expenseId', <ExpensePage />),
              only('finance.expenses.manage', '/expense-categories', <ExpenseCategoriesPage />),
              only('reports.inventory.read', '/b/:branchId/reports/stock', <StockValuePage />),
              only('reports.inventory.read', '/b/:branchId/reports/expiry', <ExpiringStockPage />),
              only('procurement.supplier-ledger.read', '/b/:branchId/reports/supplier-aging', <SupplierAgingPage />),
              only('identity.users.read', '/settings/users', <UsersPage />),
              only('identity.users.create', '/settings/users/new', <NewUserPage />),
              only('identity.users.read', '/settings/users/:userId', <UserPage />),
              only('identity.roles.read', '/settings/roles', <RolesPage />),
              only('identity.roles.manage', '/settings/roles/new', <NewRolePage />),
              only('identity.roles.manage', '/settings/roles/:roleId/edit', <EditRolePage />),
              only('org.organization.read', '/settings/organization', <OrganizationPage />),
              only('settings.organization.manage', '/settings/organization/settings', <OrganizationSettingsPage />),
              only('org.branches.read', '/settings/branches/:branchId', <BranchPage />),
              only('settings.branch.manage', '/settings/branches/:branchId/settings', <BranchSettingsPage />),
              only('notifications.read', '/notifications', <NotificationsPage />),
              only('settings.operations.read', '/settings/operations', <OperationsPage />),
              only('notifications.rules.manage', '/settings/notification-rules', <RulesPage />),
              only('audit.logs.read', '/audit', <AuditPage />),
              only('audit.logs.read', '/audit/activity', <ActivityPage />),
              only('audit.reports.read', '/audit/suspicious', <SuspiciousActivityPage />),
              only('audit.chain.verify', '/audit/chain', <ChainPage />),
            ],
          },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
];
