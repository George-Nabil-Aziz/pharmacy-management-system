import { toWesternDigits } from '../../lib/format';
import type { TradeNames } from '../../lib/useMedicineNames';

export const STATUSES = ['Draft', 'Posted', 'Reversed'] as const;
export const INVOICING_STATUSES = ['NotInvoiced', 'PartiallyInvoiced', 'FullyInvoiced'] as const;

export interface ReceiptSupplier {
  id: string;
  code: string;
  nameAr: string | null;
  nameEn: string | null;
  status: 'Active' | 'Inactive';
}

export interface ReceiptMedicine extends TradeNames {
  id: string;
  code: string;
  strengthText: string | null;
}

/** What was ordered of a medicine. */
export interface OrderedLine {
  orderedPacks: number;
  /** Ordered and not received yet. */
  outstandingPacks: number;
  expectedUnitCostPerPack: number;
}

/** `GET …/purchase-orders/{id}/receivable-lines` */
export interface ReceivableOrder {
  id: string;
  number: string;
  supplier: ReceiptSupplier;
  lines: (OrderedLine & { id: string; medicine: ReceiptMedicine; expectedBonusPacks: number; receivedBonusPacks: number })[];
}

/** The amounts are calculated by the server when the draft is saved. */
export interface ReceiptLine {
  id: string;
  medicine: ReceiptMedicine;
  packSize: number;
  batchNumber: string;
  expiryDate: string;
  manufactureDate: string | null;
  paidPacks: number;
  bonusPacks: number;
  unitCostPerPack: number;
  discountPercent: number;
  netAmount: number;
  receivedBaseUnits: number;
  /** Per unit, bonus included. */
  effectiveUnitCost: number;
  remainingShelfLifeDays: number | null;
  shelfLifeOverrideReason: string | null;
  /** Set only when the posting needed the reason. */
  shelfLifeOverrideBy: string | null;
  /** Only in a receipt for a purchase order. The difference is null when nothing was paid. */
  orderLine?: (OrderedLine & { priceDifference: number | null; priceDifferencePercent: number | null }) | null;
  /** Packs that posted supplier invoices contain. */
  invoicedPaidPacks: number;
}

export interface Receipt {
  id: string;
  status: (typeof STATUSES)[number];
  /** Given by the posting. */
  number: string | null;
  purchaseOrder?: { id: string; number: string } | null;
  supplier: ReceiptSupplier;
  supplierDeliveryNoteNumber: string | null;
  supplierInvoiceReference: string | null;
  supplierDeliveryDate: string;
  notes: string | null;
  totalNetAmount: number;
  postedAt: string | null;
  postedBy: string | null;
  reversedAt: string | null;
  reversedBy: string | null;
  reversalReason: string | null;
  createdAt: string;
  /** Null when nothing can be invoiced: it is not posted, or every pack was free. */
  invoicingStatus: (typeof INVOICING_STATUSES)[number] | null;
  lines: ReceiptLine[];
}

export interface ReceiptListItem extends Pick<Receipt, 'id' | 'status' | 'number' | 'supplier' | 'supplierDeliveryNoteNumber' | 'supplierDeliveryDate' | 'totalNetAmount' | 'invoicingStatus'> {
  /** Day of the posting. */
  businessDate: string | null;
  purchaseOrderNumber?: string | null;
  lineCount: number;
}

/** A line below the minimum shelf life; `line` is its position, from 0. */
export interface ShortShelfLife {
  line: number;
  remainingDays: number;
  minimumDays: number;
}

export interface Purchase {
  receiptId: string;
  receiptNumber: string;
  businessDate: string;
  branchId: string;
  branchName: string;
  supplier: ReceiptSupplier;
  medicine: ReceiptMedicine;
  batchNumber: string;
  expiryDate: string;
  paidPacks: number;
  bonusPacks: number;
  unitCostPerPack: number;
  discountPercent: number;
  effectiveUnitCost: number;
}

export const receiptsPath = (branchId: string) => `/branches/${branchId}/goods-receipts`;
export const receiptsPage = (branchId: string) => `/b/${branchId}/procurement/receipts`;
export const receiptsKey = (branchId: string) => [['branch', branchId], 'goods-receipts'];
export const receiptKey = (branchId: string, id: string) => [...receiptsKey(branchId), 'detail', id];

/**
 * An expiry date as it is typed from a pack: `11/2028`, `11/28`, `1128` or a whole date such as `30/11/2028`. Returns what
 * the server reads (`11/2028` or `2028-11-30`), or null when it is no date.
 */
export function readExpiry(typed: string): string | null {
  const text = toWesternDigits(typed).trim();
  const iso = /^(\d{4})-(\d{2})-(\d{2})$/.exec(text);
  const day = /^(\d{1,2})[/. -](\d{1,2})[/. -](\d{4})$/.exec(text);
  if (iso || day) {
    const [year, month, date] = iso ? iso.slice(1) : day!.slice(1).reverse();
    const written = `${year}-${month.padStart(2, '0')}-${date.padStart(2, '0')}`;
    const parsed = new Date(`${written}T00:00:00Z`);
    return !Number.isNaN(parsed.getTime()) && parsed.toISOString().startsWith(written) ? written : null;
  }
  const month = /^(\d{1,2})[/. -]?(\d{4}|\d{2})$/.exec(text);
  if (!month || Number(month[1]) < 1 || Number(month[1]) > 12) return null;
  return `${month[1].padStart(2, '0')}/${month[2].length === 2 ? '20' : ''}${month[2]}`;
}

/** An expiry date as it stands on a pack: only month and year when it is the last day of the month. */
export function showExpiry(date: string): string {
  if (!/^\d{4}-/.test(date)) return date;
  const [year, month, day] = date.slice(0, 10).split('-');
  const lastDay = new Date(Date.UTC(Number(year), Number(month), 0)).getUTCDate();
  return Number(day) === lastDay ? `${month}/${year}` : `${day}/${month}/${year}`;
}
