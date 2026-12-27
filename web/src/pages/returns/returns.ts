import type { Language } from '../../stores/preferences';
import type { RequiredOverride } from '../../ui/OverrideDialog';
import { poundsText } from '../cash/cash';
import { piastres } from '../pos/pos';
import type { FORMATS, Invoice, METHODS } from '../sales/sales';

export const RETURN_STATUSES = ['PendingApproval', 'Completed', 'Rejected'] as const;
export const DISPOSITIONS = ['PendingInspection', 'Restocked', 'Discarded'] as const;

export interface ReturnListItem {
  id: string;
  /** Null until the return is completed. */
  returnNumber: string | null;
  status: (typeof RETURN_STATUSES)[number];
  saleId: string;
  invoiceNumber: string;
  businessDate: string;
  createdByName: string;
  refundTotal: number;
}

export interface ReturnLine {
  id: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  isControlled: boolean;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  batchNumber: string;
  expiryDate: string;
  quantityBaseUnits: number;
  refundAmount: number;
  disposition: (typeof DISPOSITIONS)[number];
  dispositionNote: string | null;
}

export interface SalesReturn extends ReturnListItem {
  reason: string;
  outOfWindow: boolean;
  overrideReason: string | null;
  taxRefundTotal: number;
  createdAt: string;
  createdByUserId: string;
  completedAt: string | null;
  rejection: { rejectedAt: string; reason: string } | null;
  lines: ReturnLine[];
  refunds: { id: string; method: (typeof METHODS)[number]; amount: number; terminalReference: string | null }[];
  prints: { copyNumber: number }[];
  /** Of a return that waits: how the sale was paid. */
  suggestedRefunds?: ReturnQuote['refunds'];
  /** Of a return that waits: refunds of the other returns of the sale, which count for the approval limit too. */
  otherReturnsTotal?: number;
}

export interface Returnable {
  invoiceNumber: string;
  /** Last day without an approval. */
  returnableUntil: string;
  outOfWindow: boolean;
  lines: {
    saleLineId: string;
    medicineNameEn: string;
    medicineNameAr: string | null;
    isControlled: boolean;
    baseUnitNameEn: string;
    baseUnitNameAr: string | null;
    batches: { allocationId: string; batchNumber: string; expiryDate: string; quantityBaseUnits: number; returnableQuantityBaseUnits: number }[];
  }[];
}

export interface ReturnQuote {
  refundTotal: number;
  /** Refunds of the other returns of the sale, waiting ones included: the limit is for all of them together. */
  otherReturnsTotal: number;
  /** How it was paid: cash first. */
  refunds: { method: (typeof METHODS)[number]; amount: number; cardLast4: string | null }[];
  approvalReasons: ('AmountAboveThreshold' | 'OutsideWindow' | 'ControlledMedicine')[];
  requiredOverride: RequiredOverride | null;
}

export interface InspectionItem {
  returnId: string;
  lineId: string;
  returnNumber: string;
  returnDate: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  isControlled: boolean;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  batchNumber: string;
  expiryDate: string;
  quantityBaseUnits: number;
  ageDays: number;
  /** Waits for more than 7 days. */
  isOverdue: boolean;
}

/** What is printed for a completed return. */
export interface ReturnReceipt extends Pick<Invoice, 'copyNumber' | 'isCopy' | 'printedAt' | 'timeZone' | 'footer' | 'seller'> {
  format: (typeof FORMATS)[number];
  language: Language;
  return: SalesReturn;
}

export const returnsPath = (branchId: string) => `/branches/${branchId}/sales-returns`;
export const returnsPage = (branchId: string) => `/b/${branchId}/returns`;
export const returnsKey = (branchId: string) => [['branch', branchId], 'returns'];

/** What the refund of a return is made of, as it is typed: a part in cash, the rest on the card. */
export interface RefundInput {
  cash: string;
  reference: string;
}

/** The part of the suggested refunds that is paid in cash; the reference of the card is typed. */
export const suggestedInput = (refunds: ReturnQuote['refunds']): RefundInput => ({ cash: poundsText(Math.round(refunds.filter((r) => r.method === 'Cash').reduce((sum, r) => sum + r.amount, 0) * 100)), reference: '' });

export const isReference = (reference: string) => /^[A-Za-z0-9]{4,40}$/.test(reference);

/** The refunds for a total in piastres; null while they are not complete. */
export function refundsOf(total: number, { cash, reference }: RefundInput): { method: string; amount: string; terminalReference?: string }[] | null {
  const inCash = cash.trim() === '' ? 0 : piastres(cash);
  if (inCash === null || inCash > total) return null;
  const onCard = total - inCash;
  if (onCard > 0 && !isReference(reference)) return null;
  return [...(inCash > 0 ? [{ method: 'Cash', amount: poundsText(inCash) }] : []), ...(onCard > 0 ? [{ method: 'Card', amount: poundsText(onCard), terminalReference: reference }] : [])];
}
