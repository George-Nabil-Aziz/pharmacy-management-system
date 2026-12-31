import { useCan } from '../../auth/session';
import { useEntityPath } from '../../lib/useEntityPath';
import type { Page } from '../../ui/DataTable';

export const PRESETS = ['Today', 'Yesterday', 'Last7Days', 'Last30Days', 'ThisWeek', 'LastWeek', 'ThisMonth', 'LastMonth', 'ThisQuarter', 'ThisYear', 'LastYear'] as const;
export const ANALYSIS_GROUPS = ['medicine', 'category', 'cashier', 'hourOfDay', 'paymentMethod'] as const;
/** One row of the sales trend. */
export const GRANULARITIES = ['day', 'week', 'month'] as const;
export const DISPOSITIONS = ['PendingInspection', 'Restocked', 'Discarded'] as const;
export const LOSS_TYPES = ['WriteOffDamaged', 'WriteOffExpired', 'DiscardedReturn', 'StocktakeVariance'] as const;
/** Of a new calculation of the daily figures. */
export const REBUILD_STATUSES = ['Queued', 'Running', 'Completed', 'Failed'] as const;
export const STOCK_CLASSES = ['Sellable', 'DoNotSellWindow', 'Expired', 'Quarantined'] as const;

/** Answer of every report. `totals` belongs to all rows that match the filters, not only to this page. */
export interface ReportPage<Row, Totals = Row> extends Page<Row> {
  meta: {
    report: string;
    businessDate: string;
    /** Only in a report of one day. */
    asOf?: string;
    /** Missing for a report of the present stock. */
    from?: string;
    to?: string;
    currency: string;
    dataAsOf: string;
  };
  totals: Totals;
}

/** All amounts are without tax, except payments and refunds. */
export interface DailySales {
  /** Missing in the totals. */
  businessDate?: string;
  saleCount: number;
  grossSales: number;
  discounts: number;
  salesReturns: number;
  netSales: number;
  netTaxCollected: number;
  payments: { method: string; received: number; refunded: number }[];
  /** Null without any sale. */
  averageBasket: number | null;
  voidCount: number;
  voidedAmount: number;
}

export interface MedicineRef {
  id: string;
  code: string;
  nameEn: string;
  nameAr: string | null;
}

export interface CategoryRef {
  id: string;
  nameEn: string;
  nameAr: string | null;
}

/** Of a date, a medicine or a category; of nothing in the totals. */
export interface Profit {
  businessDate?: string;
  medicine?: MedicineRef;
  category?: CategoryRef;
  netSales: number;
  cogsSold: number;
  cogsRestocked: number;
  cogs: number;
  grossProfit: number;
  /** Null without net sales. */
  grossMarginPct: number | null;
  negativeMargin: boolean;
}

export interface CashDifference {
  session?: { id: string; businessDate: string; cashierName: string; openedAt: string; closedAt: string; closedByName: string; varianceNote: string | null; refusedCounts: number };
  expectedCash: number;
  countedCash: number;
  /** Counted minus expected: negative when cash is missing. */
  variance: number;
  shortages: number;
  overages: number;
}

export interface BatchRef {
  id: string;
  batchNumber: string;
  expiryDate: string;
  class: (typeof STOCK_CLASSES)[number];
  unitCost: number;
}

export interface StockValue {
  batch?: BatchRef;
  medicine?: MedicineRef;
  category?: CategoryRef;
  onHand: number;
  reserved: number;
  value: number;
  /** Missing for a single batch. */
  classes?: { sellable: number; doNotSellWindow: number; expired: number; quarantined: number };
}

export interface ExpiringStock {
  section: 'Expired' | 'NearExpiry';
  batch?: BatchRef;
  medicine?: MedicineRef;
  /** 0 or negative when it has expired. */
  daysToExpiry?: number;
  onHand: number;
  costValue: number;
  retailValue: number;
}

/** `overdue` is the sum of the four late buckets. `balance` is the opening balance and the five buckets minus the unapplied credits. */
export interface SupplierAging {
  /** Missing in the totals. */
  supplier: { id: string; code: string; nameAr: string | null; nameEn: string | null } | null;
  openingBalance: number;
  notDue: number;
  days1To30: number;
  days31To60: number;
  days61To90: number;
  over90: number;
  unappliedCredits: number;
  balance: number;
  overdue: number;
}

export const reportsPath = (branchId: string) => `/branches/${branchId}/reports`;
export const reportsPage = (branchId: string) => `/b/${branchId}/reports`;
export const reportsKey = (branchId: string) => [['branch', branchId], 'reports'];

export const useCanExport = () => useCan('reports.export');

/** The names of a medicine of a report as MedicineName reads them, with its page when the user may open it. */
export function useMedicineLink() {
  const pathOf = useEntityPath();
  return (m: MedicineRef) => ({ medicine: { tradeNameEn: m.nameEn, tradeNameAr: m.nameAr }, to: pathOf({ type: 'Medicine', id: m.id }) ?? undefined });
}
