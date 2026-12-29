import type { ReceiptMedicine, ReceiptSupplier } from '../receipts/receipts';

export const purchasingKey = (branchId: string) => [['branch', branchId], 'purchasing'];

/** A medicine that has to be ordered. Quantities are base units, except the packs. */
export interface Suggestion {
  medicine: ReceiptMedicine & { packSize: number };
  sellable: number;
  onOrder: number;
  minQuantity: number;
  maxQuantity: number;
  suggestedPacks: number;
  /** In orders that nobody has approved yet. */
  waitingPacks: number;
  /** Who delivered it last; null when nobody did. */
  supplier: ReceiptSupplier | null;
  lowSince: string | null;
  /** Only for those who may see costs. */
  lastUnitCostPerPack?: number;
}

export interface CreatedOrder {
  id: string;
  number: string;
  supplier: ReceiptSupplier;
  lineCount: number;
  totalAmount: number;
}
