import { z } from 'zod';
import { ApiError } from '../../api/client';
import { asText, decimalText, orNull, requiredText, wholeText } from '../../lib/fields';
import type { Invoice, SourceLine } from './invoices';

const QUANTITY = 'PROCUREMENT.INVALID_QUANTITY';
const COST = 'PROCUREMENT.INVALID_UNIT_COST';
const DISCOUNT = 'PROCUREMENT.INVALID_DISCOUNT';

const lineSchema = z.object({
  /** Id of the receipt line. */
  key: z.string(),
  included: z.boolean(),
  invoicedPacks: z.string(),
  unitCostPerPack: z.string(),
  discountPercent: z.string(),
});
/** Only for the lines of the invoice: what was typed in a line that was taken out again does not matter. */
const typedLine = z.object({
  invoicedPacks: wholeText(1, 100_000, QUANTITY).refine((v) => v !== '', QUANTITY),
  unitCostPerPack: decimalText(4, COST).refine((v) => v !== '', COST),
  discountPercent: decimalText(2, DISCOUNT).refine((v) => Number(v) <= 100, DISCOUNT),
});

export const invoiceSchema = z.object({
  supplierInvoiceNumber: requiredText,
  invoiceDate: z.string().min(1, 'COMMON.REQUIRED'),
  dueDate: z.string(),
  supplierStatedTotal: decimalText(2, 'COMMON.OUT_OF_RANGE').refine((v) => v !== '', 'COMMON.REQUIRED'),
  headerDiscountAmount: decimalText(2, DISCOUNT),
  notes: z.string(),
  lines: z.array(
    lineSchema.transform((line, context) => {
      if (!line.included) return line;
      const typed = typedLine.safeParse(line);
      if (typed.success) return { ...line, ...typed.data };
      for (const issue of typed.error.issues) context.addIssue({ code: 'custom', path: issue.path, message: issue.message });
      return line;
    }),
  ),
});
export type InvoiceValues = z.infer<typeof invoiceSchema>;
export type LineValues = InvoiceValues['lines'][number];

const amountText = (value: number) => (value === 0 ? '' : String(value));

/** The rows offer every received line; those of the invoice are included. `receiptId` includes a whole receipt in a new invoice. */
export function invoiceValues(invoice: Invoice | undefined, rows: SourceLine[], today: string, receiptId: string): InvoiceValues {
  const lines = new Map(invoice?.lines.map((l) => [l.goodsReceiptLineId, l]));
  return {
    supplierInvoiceNumber: invoice?.supplierInvoiceNumber ?? asText(rows.find((r) => r.receiptId === receiptId)?.supplierInvoiceReference),
    invoiceDate: invoice?.invoiceDate ?? today,
    dueDate: asText(invoice?.dueDate),
    supplierStatedTotal: asText(invoice?.supplierStatedTotal),
    headerDiscountAmount: amountText(invoice?.headerDiscountAmount ?? 0),
    notes: asText(invoice?.notes),
    lines: rows.map((r) => {
      const line = lines.get(r.id);
      return {
        key: r.id,
        included: line !== undefined || r.receiptId === receiptId,
        invoicedPacks: String(line?.invoicedPacks ?? r.remainingPacks),
        unitCostPerPack: String((line ?? r).unitCostPerPack),
        discountPercent: amountText((line ?? r).discountPercent),
      };
    }),
  };
}

export const invoiceBody = ({ lines, ...header }: InvoiceValues, supplierId: string) => ({
  ...header,
  supplierId,
  dueDate: orNull(header.dueDate),
  headerDiscountAmount: header.headerDiscountAmount || '0', // stays text, so it never becomes a floating point number
  lines: lines
    .filter((l) => l.included)
    .map((l) => ({ goodsReceiptLineId: l.key, invoicedPacks: Number(l.invoicedPacks), unitCostPerPack: l.unitCostPerPack, discountPercent: l.discountPercent || '0' })),
});

/** The server counts only the lines of the invoice; this names the rows of the form instead. */
export function withRows(error: unknown, lines: InvoiceValues['lines']): unknown {
  if (!(error instanceof ApiError)) return error;
  const rows = lines.flatMap((l, i) => (l.included ? [i] : []));
  const fields = Object.entries(error.fieldErrors).map(([name, codes]) => [name.replace(/^lines\[(\d+)\]/, (_, line: string) => `lines[${rows[Number(line)]}]`), codes]);
  return new ApiError(error.status, error.code, error.message, error.traceId, Object.fromEntries(fields) as Record<string, string[]>, error.extensions);
}
