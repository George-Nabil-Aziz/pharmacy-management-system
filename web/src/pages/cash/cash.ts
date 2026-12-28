import { useQuery } from '@tanstack/react-query';
import { apiFetch, hasCode } from '../../api/client';

export interface CashSession {
  id: string;
  userId: string;
  userName: string;
  status: 'Open' | 'Closed';
  openedAt: string;
  openingBusinessDate: string;
  openingFloat: number;
  /** Counts that were refused because they differed too much and had no explanation. */
  refusedCounts: number;
  /** Missing while the session is open: the cashier counts without knowing what is expected. */
  closing?: {
    type: 'Normal' | 'Forced';
    closedAt: string;
    closedByName: string;
    countedCash: number;
    denominations: { denomination: number; count: number }[] | null;
    expectedCash: number;
    /** Counted minus expected: negative when cash is missing. */
    variance: number;
    varianceNote: string | null;
    forceCloseReason: string | null;
  };
}

/** Z for a closed session, X (not final) for an open one. Every amount is positive. */
export interface CashReport {
  type: 'X' | 'Z';
  session: CashSession;
  openingFloat: number;
  cashSales: number;
  cashVoids: number;
  cashRefunds: number;
  cashIn: number;
  cashOut: number;
  expensePayouts: number;
  /** Into this drawer; the expense can have been paid from another one. */
  expensePayoutReversals: number;
  expectedCash: number;
  /** Voided sales are only in the figures of the voids. Returns belong to the session that paid the refund. */
  sales: {
    saleCount: number;
    /** Before discounts, as on the receipts: with tax when the prices include it. */
    grossAmount: number;
    discountAmount: number;
    /** With tax, before returns. */
    totalAmount: number;
    voidCount: number;
    voidAmount: number;
    returnCount: number;
    /** With tax. */
    returnTotalAmount: number;
    /** Without tax, after returns. */
    netSalesAmount: number;
    /** Of the sales; the returned tax is separate, not subtracted. */
    taxes: { ratePercent: number; netAmount: number; taxAmount: number; returnedNetAmount: number; returnedTaxAmount: number }[];
    payments: { method: string; received: number; voided: number; refunded: number }[];
  };
}

export const cashPath = (branchId: string) => `/branches/${branchId}/cash-sessions`;
export const cashPage = (branchId: string) => `/b/${branchId}/cash-sessions`;
export const cashKey = (branchId: string) => [['branch', branchId], 'cash-sessions'];

/** The open session of the user in the branch; null when there is none. */
export function useOwnSession(branchId: string) {
  return useQuery({
    queryKey: [...cashKey(branchId), 'current'],
    queryFn: async () => {
      try {
        return await apiFetch<CashSession>(`${cashPath(branchId)}/current`);
      } catch (error) {
        if (hasCode(error, 'COMMON.NOT_FOUND')) return null;
        throw error;
      }
    },
    staleTime: 0,
  });
}

export const REASON_CATEGORIES = ['FloatTopUp', 'BankDeposit', 'PettyExpense', 'ChangeExchange', 'Other'] as const;

/** Notes and coins in piastres, so that counting them stays in whole numbers. */
export const DENOMINATIONS = [20_000, 10_000, 5_000, 2_000, 1_000, 500, 100, 50, 25];

/** An amount in piastres as the decimal text the API reads: 182450 is `1824.50`. */
export const poundsText = (piastres: number) => `${Math.trunc(piastres / 100)}.${String(piastres % 100).padStart(2, '0')}`;

/** The counted cash in piastres; `counts` belongs to DENOMINATIONS. Null when nothing was counted, NaN when a count is no number. */
export function countedPiastres(counts: string[]): number | null {
  return counts.every((c) => c === '') ? null : counts.reduce((sum, count, i) => sum + Number(count) * DENOMINATIONS[i], 0);
}
