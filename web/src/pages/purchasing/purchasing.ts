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

/** Rates in percent; null when there is nothing to measure. */
export interface SupplierPerformance {
  supplier: ReceiptSupplier;
  receiptCount: number;
  datedOrders: number;
  onTimeOrders: number;
  onTimePercent: number | null;
  orderedPacks: number;
  receivedPacks: number;
  fillRatePercent: number | null;
  priceVariancePercent: number | null;
  returnRatePercent: number | null;
}

export interface PerformanceList {
  from: string;
  to: string;
  items: SupplierPerformance[];
}

/** Prices are null when every pack was free. */
export interface SupplierPrice {
  lastPackPrice: number | null;
  lowestPackPrice: number | null;
  highestPackPrice: number | null;
  averagePackPrice: number | null;
  unitCost: number;
  bonusRatio: number | null;
  paidPacks: number;
  bonusPacks: number;
  receiptCount: number;
}

export interface PriceList {
  from: string;
  to: string;
  items: { supplier: ReceiptSupplier; price: SupplierPrice }[];
}
