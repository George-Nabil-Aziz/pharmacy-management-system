import { z } from 'zod';
import { decimalText, asText, orNull, wholeText } from '../../lib/fields';
import { localName } from '../../lib/localName';
import type { Language } from '../../stores/preferences';
import type { ReceiptMedicine, ReceiptSupplier } from '../receipts/receipts';

export const STATUSES = ['Draft', 'Submitted', 'Approved', 'PartiallyReceived', 'Received', 'Closed', 'Cancelled'] as const;

export interface OrderLine {
  id: string;
  medicine: ReceiptMedicine;
  packSize: number;
  orderedPacks: number;
  expectedBonusPacks: number;
  expectedUnitCostPerPack: number;
  /** Calculated by the server when the draft is saved. */
  lineAmount: number;
  receivedPaidPacks: number;
  receivedBonusPacks: number;
  outstandingPacks: number;
}

export interface Order {
  id: string;
  status: (typeof STATUSES)[number];
  number: string;
  supplier: ReceiptSupplier;
  expectedDeliveryDate: string | null;
  notes: string | null;
  totalAmount: number;
  submittedAt: string | null;
  submittedBy: string | null;
  creditLimitAcknowledgedBy: string | null;
  /** `BelowThreshold`: nobody had to approve it. */
  approvalMode: 'Manual' | 'BelowThreshold' | null;
  approvedAt: string | null;
  approvedBy: string | null;
  /** Of a draft that was sent back. */
  rejectedAt: string | null;
  rejectedBy: string | null;
  rejectionReason: string | null;
  cancelledAt: string | null;
  cancelledBy: string | null;
  cancellationReason: string | null;
  closedAt: string | null;
  closedBy: string | null;
  closeReason: string | null;
  createdAt: string;
  createdBy: string;
  editedBy: string[];
  lines: OrderLine[];
}

export interface OrderListItem extends Pick<Order, 'id' | 'status' | 'number' | 'supplier' | 'expectedDeliveryDate' | 'totalAmount' | 'createdAt'> {
  lineCount: number;
}

/** Why the credit limit is exceeded; only for those who may see the supplier accounts. */
export interface Credit {
  balance: number;
  openOrders: number;
  order: number;
  projected: number;
  limit: number;
}

export const ordersPath = (branchId: string) => `/branches/${branchId}/purchase-orders`;
export const ordersPage = (branchId: string) => `/b/${branchId}/procurement/purchase-orders`;
export const ordersKey = (branchId: string) => [['branch', branchId], 'purchase-orders'];
export const orderKey = (branchId: string, id: string) => [...ordersKey(branchId), 'detail', id];

const QUANTITY = 'PROCUREMENT.INVALID_QUANTITY';
const COST = 'PROCUREMENT.INVALID_UNIT_COST';
const isPositive = (decimal: string) => /[1-9]/.test(decimal);

const lineSchema = z.object({
  /** Finds the line again after others were added or removed. */
  key: z.string(),
  medicineId: z.string(),
  medicineName: z.string(),
  orderedPacks: wholeText(0, 100_000, QUANTITY).refine(isPositive, QUANTITY),
  expectedBonusPacks: wholeText(0, 100_000, QUANTITY),
  expectedUnitCostPerPack: decimalText(4, COST).refine(isPositive, COST),
});
export type OrderLineValues = z.infer<typeof lineSchema>;

export const orderSchema = z.object({
  supplier: z
    .object({ id: z.string(), label: z.string() })
    .nullable()
    .refine((v): boolean => v !== null, 'COMMON.REQUIRED'),
  expectedDeliveryDate: z.string(),
  notes: z.string(),
  lines: z.array(lineSchema),
});
export type OrderValues = z.infer<typeof orderSchema>;

export const orderValues = (o: Order | undefined, language: Language, nameOf: (line: OrderLine) => string): OrderValues => ({
  supplier: o ? { id: o.supplier.id, label: localName(o.supplier, language) } : null,
  expectedDeliveryDate: asText(o?.expectedDeliveryDate),
  notes: asText(o?.notes),
  lines: (o?.lines ?? []).map((l) => ({
    key: l.id,
    medicineId: l.medicine.id,
    medicineName: nameOf(l),
    orderedPacks: String(l.orderedPacks),
    expectedBonusPacks: l.expectedBonusPacks === 0 ? '' : String(l.expectedBonusPacks),
    expectedUnitCostPerPack: String(l.expectedUnitCostPerPack),
  })),
});

export const orderBody = ({ supplier, expectedDeliveryDate, notes, lines }: OrderValues) => ({
  supplierId: supplier?.id,
  expectedDeliveryDate: orNull(expectedDeliveryDate),
  notes,
  lines: lines.map((l) => ({
    medicineId: l.medicineId,
    orderedPacks: Number(l.orderedPacks),
    expectedBonusPacks: Number(l.expectedBonusPacks),
    expectedUnitCostPerPack: l.expectedUnitCostPerPack, // stays text, so it never becomes a floating point number
  })),
});

/** The last purchase cost is kept for one unit with 4 decimals; whole ten-thousandths keep the product exact. */
export const packCost = (unitCost: number, packSize: number) => String((Math.round(unitCost * 10_000) * packSize) / 10_000);
