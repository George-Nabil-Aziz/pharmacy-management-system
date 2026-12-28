import { z } from 'zod';
import { decimalText } from '../../lib/fields';
import { toWesternDigits } from '../../lib/format';
import { piastres } from '../pos/pos';
import type { ReceiptSupplier } from '../receipts/receipts';

export const METHODS = ['Cash', 'BankTransfer', 'Cheque'] as const;
export const STATUSES = ['Recorded', 'Reversed'] as const;

export interface PaymentListItem {
  id: string;
  number: string;
  status: (typeof STATUSES)[number];
  supplier: ReceiptSupplier;
  paymentDate: string;
  method: (typeof METHODS)[number];
  amount: number;
  /** Credit with the supplier that no invoice used yet. */
  unallocatedAmount: number;
}

export interface PaymentAllocation {
  id: string;
  supplierInvoiceId: string;
  invoiceNumber: string;
  supplierInvoiceNumber: string;
  dueDate: string;
  /** Negative when the reversal of the payment took it back. */
  amount: number;
}

export interface Payment extends PaymentListItem {
  allocatedAmount: number;
  bankReference: string | null;
  chequeNumber: string | null;
  chequeBankName: string | null;
  chequeDueDate: string | null;
  notes: string | null;
  recordedAt: string;
  recordedByName: string;
  reversedAt: string | null;
  reversedByName: string | null;
  reversalReason: string | null;
  allocations: PaymentAllocation[];
}

export interface OpenInvoice {
  id: string;
  number: string;
  supplierInvoiceNumber: string;
  dueDate: string;
  isOverdue: boolean;
  outstandingAmount: number;
  /** The oldest due invoices first, as the server proposes it for the asked amount. */
  proposedAmount: number;
}

export interface OpenInvoices {
  items: OpenInvoice[];
  totalOutstanding: number;
  /** What the branch owes the supplier in all; negative when the supplier owes the pharmacy. */
  balance: number;
  unallocatedPayments: number;
}

export const paymentsPath = (branchId: string) => `/branches/${branchId}/supplier-payments`;
export const paymentsPage = (branchId: string) => `/b/${branchId}/procurement/supplier-payments`;
export const paymentsKey = (branchId: string) => [['branch', branchId], 'supplier-payments'];
export const openInvoicesPath = (branchId: string, supplierId: string) => `/branches/${branchId}/suppliers/${supplierId}/open-invoices`;
export const invoicePage = (branchId: string, id: string) => `/b/${branchId}/procurement/supplier-invoices/${id}`;

const AMOUNT = 'PROCUREMENT.PAYMENT_AMOUNT_INVALID';
const DETAILS = 'PROCUREMENT.PAYMENT_METHOD_DETAILS_REQUIRED';

/** The rules of PaymentInput that need no look-up. */
export const paymentSchema = z
  .object({
    paymentDate: z.string().min(1, 'PROCUREMENT.PAYMENT_DATE_INVALID'),
    method: z.enum(METHODS),
    amount: decimalText(2, AMOUNT).refine((v) => Number(v) > 0, AMOUNT),
    bankReference: z.string(),
    chequeNumber: z.string(),
    chequeBankName: z.string(),
    chequeDueDate: z.string(),
    notes: z.string(),
  })
  .superRefine((v, context) => {
    const needed = v.method === 'BankTransfer' ? (['bankReference'] as const) : v.method === 'Cheque' ? (['chequeNumber', 'chequeBankName', 'chequeDueDate'] as const) : [];
    for (const name of needed) if (v[name].trim() === '') context.addIssue({ code: 'custom', path: [name], message: DETAILS });
  });
export type PaymentValues = z.infer<typeof paymentSchema>;

/** Only the details of the chosen method. */
export const paymentBody = ({ bankReference, chequeNumber, chequeBankName, chequeDueDate, ...rest }: PaymentValues) => ({
  ...rest,
  ...(rest.method === 'BankTransfer' && { bankReference }),
  ...(rest.method === 'Cheque' && { chequeNumber, chequeBankName, chequeDueDate }),
});

/** What the user typed for each invoice, by its id. */
export type Typed = Record<string, string>;

export interface Allocated {
  /** As the API takes it, without the invoices that get nothing. */
  body: { supplierInvoiceId: string; amount: string }[];
  /** In piastres. */
  total: number;
  /** Error code for each invoice whose amount cannot be used. */
  errors: Record<string, string>;
}

/** Reads the amounts of the table; the server checks them again. */
export function readAllocations(invoices: OpenInvoice[], typed: Typed): Allocated {
  const result: Allocated = { body: [], total: 0, errors: {} };
  for (const invoice of invoices) {
    const text = toWesternDigits(typed[invoice.id] ?? '').trim();
    const amount = text === '' ? 0 : piastres(text);
    if (amount === null) result.errors[invoice.id] = AMOUNT;
    else if (amount > Math.round(invoice.outstandingAmount * 100)) result.errors[invoice.id] = 'PROCUREMENT.ALLOCATION_EXCEEDS_OUTSTANDING';
    else if (amount > 0) result.body.push({ supplierInvoiceId: invoice.id, amount: text });
    result.total += amount ?? 0;
  }
  return result;
}

export const proposal = (invoices: OpenInvoice[]): Typed => Object.fromEntries(invoices.map((i) => [i.id, i.proposedAmount > 0 ? String(i.proposedAmount) : '']));
