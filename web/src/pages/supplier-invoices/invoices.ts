import type { ReceiptMedicine, ReceiptSupplier } from '../receipts/receipts';

export const STATUSES = ['Draft', 'Posted', 'PartiallyPaid', 'Paid', 'Cancelled'] as const;

/** What of a flagged line differs too much from the receipt or the order. */
export const DIFFERENCES = ['Price', 'Discount', 'Both'] as const;
export type Difference = (typeof DIFFERENCES)[number];

/** A received line that an invoice can contain. */
export interface SourceLine {
  /** Id of the receipt line. */
  id: string;
  receiptId: string;
  receiptNumber: string;
  receiptDate: string;
  supplierInvoiceReference?: string | null;
  medicine: ReceiptMedicine;
  batchNumber: string;
  paidPacks: number;
  /** Packs that no posted invoice contains. */
  remainingPacks: number;
  /** As received. */
  unitCostPerPack: number;
  discountPercent: number;
}

export interface UninvoicedLines {
  items: SourceLine[];
  /** More than the items when they do not fit in one invoice. */
  totalCount: number;
}

/** The amounts and the matching come from the server when the draft is saved, and again when it is posted. */
export interface InvoiceLine {
  id: string;
  goodsReceiptLineId: string;
  receiptId: string;
  receiptNumber: string;
  receiptDate: string;
  medicine: ReceiptMedicine;
  batchNumber: string;
  paidPacks: number;
  remainingPacks: number;
  invoicedPacks: number;
  unitCostPerPack: number;
  discountPercent: number;
  netAmount: number;
  taxRate: number;
  taxAmount: number;
  receiptUnitCostPerPack: number;
  receiptDiscountPercent: number;
  poUnitCostPerPack: number | null;
  priceVariancePercent: number | null;
  isFlagged: boolean;
  difference: Difference | null;
}

export interface Invoice {
  id: string;
  status: (typeof STATUSES)[number];
  /** Our own number, given by the posting. */
  number: string | null;
  supplier: ReceiptSupplier;
  supplierInvoiceNumber: string;
  invoiceDate: string;
  dueDate: string;
  notes: string | null;
  /** Sum of the lines, before the discount of the invoice. */
  subtotalNet: number;
  headerDiscountAmount: number;
  taxAmount: number;
  totalAmount: number;
  supplierStatedTotal: number;
  paidAmount: number;
  outstandingAmount: number;
  hasVariance: boolean;
  varianceReason: string | null;
  varianceApprovedBy: string | null;
  postedAt: string | null;
  postedBy: string | null;
  cancelledAt: string | null;
  cancelledBy: string | null;
  cancellationReason: string | null;
  lines: InvoiceLine[];
}

export interface InvoiceListItem extends Pick<Invoice, 'id' | 'status' | 'number' | 'supplier' | 'supplierInvoiceNumber' | 'invoiceDate' | 'dueDate' | 'totalAmount' | 'outstandingAmount' | 'hasVariance'> {
  isOverdue: boolean;
}

export interface InvoiceMatch {
  hasVariance: boolean;
  /** The total of the supplier minus the calculated one. */
  totalDifference: number;
  isTotalFlagged: boolean;
  priceTolerancePercent: number;
  totalToleranceAmount: number;
  lines: { lineId: string; receiptUnitCostPerPack: number; poUnitCostPerPack: number | null; priceVariancePercent: number | null; isFlagged: boolean; difference: Difference | null }[];
}

export const invoicesPath = (branchId: string) => `/branches/${branchId}/supplier-invoices`;
export const invoicesPage = (branchId: string) => `/b/${branchId}/procurement/supplier-invoices`;
export const invoicesKey = (branchId: string) => [['branch', branchId], 'supplier-invoices'];
export const invoiceKey = (branchId: string, id: string) => [...invoicesKey(branchId), 'detail', id];

/** The received line of an invoice line, as the list of what is not invoiced yet has it. */
export const sourceOf = (l: InvoiceLine): SourceLine => ({
  id: l.goodsReceiptLineId, receiptId: l.receiptId, receiptNumber: l.receiptNumber, receiptDate: l.receiptDate, medicine: l.medicine, batchNumber: l.batchNumber, paidPacks: l.paidPacks,
  remainingPacks: l.remainingPacks, unitCostPerPack: l.receiptUnitCostPerPack, discountPercent: l.receiptDiscountPercent,
});
