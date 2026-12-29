/** The figures of today; a tile the user may not see is missing. */
export interface DashboardData {
  businessDate: string;
  currency: string;
  dataAsOf: string;
  sales?: { netSales: number; saleCount: number; averageBasket: number | null; trend: { businessDate: string; netSales: number }[] };
  profit?: { grossProfit: number; grossMarginPct: number | null };
  lowStock?: { medicineCount: number };
  expiry?: { expired: number; nearExpiry: number };
  /** Without the own session: the count of the own drawer is blind. */
  openCash?: { sessionCount: number; cash: number; withoutOwn: boolean };
}

/** Whoever has none of these sees only the greeting. */
export const DASHBOARD_PERMISSIONS = ['reports.sales.read', 'reports.finance.read', 'reports.inventory.read'];
