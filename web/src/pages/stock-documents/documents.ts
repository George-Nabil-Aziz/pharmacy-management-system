import { useQuery } from '@tanstack/react-query';
import { apiFetch } from '../../api/client';
import type { TradeNames } from '../../lib/useMedicineNames';
import { showExpiry } from '../receipts/receipts';

export const STATUSES = ['Draft', 'PendingApproval', 'Posted', 'Rejected'] as const;
/** Why stock is corrected. A reclassification is an action of its own here, so its reason is not offered. */
export const REASONS = ['CountCorrection', 'DataEntryError', 'FoundStock', 'TheftOrLoss', 'Other'] as const;
export const RECLASSIFICATION = 'Reclassification';
export const WRITE_OFF_TYPES = ['Damaged', 'Expired'] as const;

export type Kind = 'openingBalances' | 'adjustments' | 'writeOffs';

/** The three documents that change stock by hand. They have the same life; `approve` is missing where nobody has to agree. */
export const KINDS: Record<Kind, { path: string; read: string; create: string; approve?: string; maxLines: number }> = {
  openingBalances: { path: 'opening-balances', read: 'inventory.opening-balances.manage', create: 'inventory.opening-balances.manage', maxLines: 5000 },
  adjustments: { path: 'adjustments', read: 'inventory.movements.read', create: 'inventory.adjustments.create', approve: 'inventory.adjustments.approve', maxLines: 500 },
  writeOffs: { path: 'write-offs', read: 'inventory.write-offs.create', create: 'inventory.write-offs.create', approve: 'inventory.write-offs.approve', maxLines: 500 },
};

/** Whoever may see what stock costs. */
export const COSTS = 'reports.inventory.read';

/** Whoever may give a batch a price of its own (BR-04-036). */
export const PRICES = 'catalog.prices.update';

/** Notes and reasons, as the server checks them. */
export const REASON = { min: 10, max: 500, code: 'INVENTORY.REASON_REQUIRED' };

export interface DocumentMedicine extends TradeNames {
  id: string;
  code: string;
  strengthText: string | null;
  packSize: number;
}

export interface DocumentLine {
  id: string;
  medicine: DocumentMedicine;
  direction: 'Increase' | 'Decrease' | 'Reclassify';
  /** Missing for a batch that is not in the system yet. */
  batchId: string | null;
  /** In a reclassification this is the batch that gets the stock. */
  batchNumber: string;
  expiryDate: string;
  /** Of one unit; missing for someone who may not see costs. */
  unitCost?: number;
  sellingPriceOverride: number | null;
  /** Units. */
  quantity: number;
  reasonCode: string | null;
  note: string | null;
}

export interface StockDocument {
  id: string;
  type: 'OpeningBalance' | 'StockAdjustment' | 'WriteOff';
  writeOffType?: (typeof WRITE_OFF_TYPES)[number];
  number: string | null;
  status: (typeof STATUSES)[number];
  note: string | null;
  lineCount: number;
  /** Only for someone who may see costs, and 0 until the document is submitted. */
  value?: number;
  createdAt: string;
  createdBy: string;
  /** Everybody who changed the draft: they may not approve it. */
  editedBy?: string[];
  submittedAt: string | null;
  submittedBy: string | null;
  approvedAt: string | null;
  approvedBy: string | null;
  rejectedAt: string | null;
  rejectedBy: string | null;
  rejectionReason: string | null;
  /** Only in the answer to reading one document. */
  lines?: DocumentLine[];
}

export interface Batch {
  id: string;
  medicine: DocumentMedicine;
  batchNumber: string;
  expiryDate: string;
  onHand: number;
  reserved: number;
  ineligibleReason: string | null;
}

/** The batch that gets the stock of a reclassification. The prices are own prices of a pack, or null. */
export interface ReclassificationTarget {
  /** False when the correction creates the batch, which then keeps the price. */
  exists: boolean;
  currentPrice: number | null;
  targetPrice: number | null;
}

export interface OpeningLock {
  locked: boolean;
  lockedAt: string | null;
  lockedBy: string | null;
}

export interface Shortage {
  batchId: string;
  requested: number;
  sellable: number;
}

export const inventoryPath = (branchId: string) => `/branches/${branchId}/inventory`;
export const documentsPath = (branchId: string, kind: Kind) => `${inventoryPath(branchId)}/${KINDS[kind].path}`;
export const documentsPage = (branchId: string, kind: Kind) => `/b/${branchId}/inventory/${KINDS[kind].path}`;
export const documentsKey = (branchId: string, kind: Kind) => [['branch', branchId], 'stock-documents', kind];

const lockKey = (branchId: string) => [...documentsKey(branchId, 'openingBalances'), 'lock'];

/** Whether the opening balances of the branch are closed for good. */
export function useOpeningLock(branchId: string, enabled = true) {
  return { key: lockKey(branchId), ...useQuery({ queryKey: lockKey(branchId), queryFn: () => apiFetch<OpeningLock>(`${documentsPath(branchId, 'openingBalances')}/lock`), enabled }) };
}

/** A batch by its id: a reclassification names only the batch that gets the stock. */
export function useBatch(branchId: string, id: string | null, enabled = true) {
  return useQuery({ queryKey: [['branch', branchId], 'stock-documents', 'batch', id], queryFn: () => apiFetch<Batch>(`${inventoryPath(branchId)}/batches/${id}`), enabled: enabled && id !== null }).data;
}

/** A batch as it is printed on the pack: `B2301 · 05/2027`. */
export const batchName = (b: { batchNumber: string; expiryDate: string }) => `${b.batchNumber} · ${showExpiry(b.expiryDate)}`;
