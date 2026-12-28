import { useCallback } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { StockMedicine } from '../stock/stock';

export const TYPES = ['Full', 'Cycle'] as const;
export const STATUSES = ['Draft', 'Counting', 'PendingApproval', 'Posted', 'Cancelled'] as const;
export const LINE_STATES = ['Open', 'Counted', 'Excluded', 'Returned', 'Different'] as const;
export const EXCLUSIONS = ['NotAccessible', 'CountedInOtherStocktake', 'Other'] as const;

export interface Stocktake {
  id: string;
  type: (typeof TYPES)[number];
  /** Given by the start. */
  number: string | null;
  status: (typeof STATUSES)[number];
  note: string | null;
  /** More than 1: the approver returned lines. */
  round: number;
  recountReason: string | null;
  lineCount: number;
  /** Neither counted nor excluded. */
  openCount: number;
  excludedCount: number;
  createdAt: string;
  createdBy: string;
  startedAt: string | null;
  startedBy: string | null;
  submittedAt: string | null;
  submittedBy: string | null;
  approvedAt: string | null;
  approvedBy: string | null;
  cancelledAt: string | null;
  cancelledBy: string | null;
  cancelReason: string | null;
  /** This user counted or submitted, so somebody else approves. */
  needsAnotherPerson: boolean;
  /** Scope of a cycle count; only in the answer for one stocktake. */
  medicines?: StockMedicine[];
  categoryIds?: string[];
  /** Only for approvers. */
  totals?: { lines: number; surplus: number; shortage: number; withoutCost: number };
}

/** A batch to count. The fields at the end are missing for everybody who may not approve: they count without knowing the number of the system. */
export interface StocktakeLine {
  id: string;
  medicine: StockMedicine;
  batchNumber: string;
  expiryDate: string;
  isFound: boolean;
  /** Another line has the same number and date. */
  sharesLabel: boolean;
  isOpen: boolean;
  isReturned: boolean;
  countedQuantity: number | null;
  countedAt: string | null;
  countedBy: string | null;
  excludeReason: (typeof EXCLUSIONS)[number] | null;
  excludeNote: string | null;
  batchId?: string;
  snapshotOnHand?: number;
  expected?: number;
  variance?: number;
  varianceValue?: number;
  unitCost?: number;
}

/** A line as an error names it. */
export interface NamedLine {
  lineId: string;
  medicineId: string;
  batchNumber: string;
}

export const MAX_UNITS = 1_000_000;

export const stocktakesPath = (branchId: string) => `/branches/${branchId}/inventory/stocktakes`;
export const stocktakesPage = (branchId: string) => `/b/${branchId}/inventory/stocktakes`;
export const stocktakesKey = (branchId: string) => [['branch', branchId], 'stocktakes'];

/** Reads the lines of all pages and filters again. */
export function useLinesChanged(branchId: string, id: string) {
  const queries = useQueryClient();
  return useCallback(() => queries.invalidateQueries({ queryKey: [...stocktakesKey(branchId), 'lines', id] }), [queries, branchId, id]);
}

/**
 * The moment of a time that was typed as it is on the wall of the branch (`2026-12-28T14:30`). The computer may be set to
 * another time zone. In the hour that a change of the clocks repeats, the first one is taken.
 */
export function momentIn(local: string, timeZone: string): string {
  const asUtc = Date.parse(`${local}:00Z`);
  const offsetAt = (moment: number) => {
    const parts = new Intl.DateTimeFormat('en-CA', { timeZone, hourCycle: 'h23', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' }).formatToParts(moment);
    const get = (type: string) => parts.find((p) => p.type === type)!.value;
    return Date.parse(`${get('year')}-${get('month')}-${get('day')}T${get('hour')}:${get('minute')}:${get('second')}Z`) - moment;
  };
  // The offset near the wanted moment; the second look is for a change of the clocks between the two.
  const guess = asUtc - offsetAt(asUtc);
  return new Date(asUtc - offsetAt(guess)).toISOString();
}
