import { useCan } from '../../auth/session';
import { useEntityPath } from '../../lib/useEntityPath';
import type { TradeNames } from '../../lib/useMedicineNames';

export const MOVEMENT_TYPES = ['Receipt', 'ReceiptReversal', 'Sale', 'SaleVoid', 'SalesReturn', 'AdjustmentIncrease', 'AdjustmentDecrease', 'WriteOffDamaged', 'WriteOffExpired', 'OpeningBalance', 'SupplierReturn', 'StocktakeVariance'] as const;
export const DOCUMENT_TYPES = ['GoodsReceipt', 'Sale', 'SalesReturn', 'StockAdjustment', 'WriteOff', 'OpeningBalance', 'SupplierReturn', 'Stocktake'] as const;
export const BATCH_STATUSES = ['Active', 'Depleted', 'Expired', 'Quarantined'] as const;
export const CHECKS = ['ON_HAND_SUM', 'BALANCE_AFTER', 'SEQUENCE_GAP', 'RESERVED_SUM', 'STATUS_DERIVATION'] as const;

export interface StockMedicine extends TradeNames {
  id: string;
  code: string;
  strengthText: string | null;
  packSize: number;
}

/** Stock of one medicine in the branch. All quantities are base units. */
export interface MedicineStock {
  medicine: StockMedicine;
  onHand: number;
  reserved: number;
  sellable: number;
  nearExpiry: number;
  expired: number;
  quarantined: number;
  earliestSellableExpiry: string | null;
  reorderMin: number | null;
  isLow: boolean;
  /** Missing for those who may not see costs. */
  onHandValue?: number;
}

export interface Movement {
  id: string;
  batchId: string;
  batchNumber: string;
  batchSequence: number;
  type: (typeof MOVEMENT_TYPES)[number];
  quantityDelta: number;
  /** Of the batch, not of the medicine. */
  balanceAfter: number;
  sourceDocumentType: (typeof DOCUMENT_TYPES)[number];
  sourceDocumentId: string;
  sourceDocumentNumber: string | null;
  occurredAt: string;
  businessDate: string;
  userId: string;
  /** Missing for those who may not see costs. */
  unitCost?: number;
}

export interface Batch {
  id: string;
  medicine: StockMedicine;
  batchNumber: string;
  expiryDate: string;
  supplierId: string | null;
  /** Price of a pack. */
  sellingPriceOverride: number | null;
  /** As the last posting or the nightly job left it; `ineligibleReason` is always up to date. */
  status: (typeof BATCH_STATUSES)[number];
  onHand: number;
  reserved: number;
  sellable: number;
  ineligibleReason: 'Quarantined' | 'Expired' | 'DoNotSellWindow' | null;
  quarantineReason: string | null;
  quarantinedAt: string | null;
  quarantinedBy: string | null;
  recallReference: string | null;
  createdAt: string;
  /** These two are missing for those who may not see costs. */
  unitCost?: number;
  onHandValue?: number;
  /** The last 20, newest first; only in the answer for one batch. */
  movements?: Movement[];
  /** Which documents hold the reserved stock; only in the answer for one batch. */
  reservations?: { documentType: (typeof DOCUMENT_TYPES)[number]; documentId: string; quantity: number }[];
}

/** What a recall blocked, in all branches. */
export interface Recall {
  medicineId: string;
  batchNumber: string;
  batches: { branchId: string; branchName: string; batchId: string; expiryDate: string; onHand: number; reserved: number; wasQuarantined: boolean }[];
}

export interface ReorderSetting {
  medicine: StockMedicine;
  minQuantity: number;
  maxQuantity: number;
  isActive: boolean;
  updatedAt: string;
  updatedBy: string;
  etag: string;
}

export interface LowStock {
  medicine: StockMedicine;
  sellable: number;
  minQuantity: number;
  /** These three are null when the minimum is the default of the medicine. */
  maxQuantity: number | null;
  suggestedQuantity: number | null;
  suggestedPacks: number | null;
  /** Null until the background check has seen it. */
  lowStockSince: string | null;
}

export interface ReconciliationRun {
  id: string;
  businessDate: string;
  runAt: string;
  /** Null for the nightly run. */
  requestedBy: string | null;
  batchesChecked: number;
  openFindings: number;
  newFindings: number;
}

export interface Finding {
  id: string;
  branchId: string;
  batchId: string;
  batchNumber: string;
  checkCode: (typeof CHECKS)[number];
  /** A number, or a status for STATUS_DERIVATION. */
  expectedValue: string;
  actualValue: string;
  firstDetectedAt: string;
  resolvedAt: string | null;
}

export const stockPath = (branchId: string) => `/branches/${branchId}/inventory`;
export const stockPage = (branchId: string) => `/b/${branchId}/stock`;
export const stockKey = (branchId: string) => [['branch', branchId], 'stock'];

/** Reason of a correction, as the server has it (VR-04-013). */
export const REASON = { min: 10, max: 500, code: 'INVENTORY.REASON_REQUIRED' };

/** Page of a medicine for this user: its stock card, or else its page in the catalog. */
export function useStockCardLink(branchId: string) {
  const canSeeMovements = useCan('inventory.movements.read');
  const pathOf = useEntityPath();
  return (id: string) => (canSeeMovements ? `${stockPage(branchId)}/medicines/${id}` : (pathOf({ type: 'Medicine', id }) ?? undefined));
}
