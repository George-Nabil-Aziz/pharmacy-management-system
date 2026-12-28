import { z } from 'zod';
import { ApiError } from '../../api/client';
import { asText, decimalText, orNull, wholeText } from '../../lib/fields';
import { toWesternDigits } from '../../lib/format';
import { localName } from '../../lib/localName';
import type { Language } from '../../stores/preferences';
import { readExpiry, showExpiry, type Receipt, type ReceiptLine, type ReceivableOrder } from './receipts';

export const MAX_LINES = 500;
const QUANTITY = 'PROCUREMENT.INVALID_QUANTITY';
const COST = 'PROCUREMENT.INVALID_UNIT_COST';
const DISCOUNT = 'PROCUREMENT.INVALID_DISCOUNT';
const isPositive = (decimal: string) => /[1-9]/.test(decimal);

const lineSchema = z
  .object({
    /** Finds the line again after others were added or removed. */
    key: z.string(),
    medicineId: z.string(),
    medicineName: z.string(),
    batchNumber: z.string().trim().min(1, 'PROCUREMENT.BATCH_NUMBER_INVALID'),
    expiryDate: z
      .string()
      .transform((v) => readExpiry(v) ?? '')
      .refine((v) => v !== '', 'PROCUREMENT.EXPIRY_DATE_INVALID'),
    paidPacks: wholeText(0, 100_000, QUANTITY),
    bonusPacks: wholeText(0, 100_000, QUANTITY),
    unitCostPerPack: decimalText(4, COST),
    discountPercent: decimalText(2, DISCOUNT).refine((v) => Number(v) <= 100, DISCOUNT),
    manufactureDate: z.string(),
    shelfLifeOverrideReason: z.string(),
  })
  // Checked too when another field of the line is wrong, so the user sees every mistake at once.
  .refine((v) => isPositive(v.paidPacks) || isPositive(v.bonusPacks), { path: ['paidPacks'], message: QUANTITY, when: () => true })
  .refine((v) => !isPositive(v.paidPacks) || isPositive(v.unitCostPerPack), { path: ['unitCostPerPack'], message: COST, when: () => true });
export type LineValues = z.infer<typeof lineSchema>;

export const receiptSchema = z.object({
  supplier: z
    .object({ id: z.string(), label: z.string() })
    .nullable()
    .refine((v): boolean => v !== null, 'COMMON.REQUIRED'),
  supplierDeliveryNoteNumber: z.string(),
  supplierInvoiceReference: z.string(),
  supplierDeliveryDate: z.string().min(1, 'COMMON.REQUIRED'),
  notes: z.string(),
  lines: z.array(lineSchema).max(MAX_LINES, 'PROCUREMENT.LINE_LIMIT_EXCEEDED'),
});
export type ReceiptValues = z.infer<typeof receiptSchema>;

export const newLine = (medicineId: string, medicineName: string): LineValues => ({
  key: crypto.randomUUID(), medicineId, medicineName, batchNumber: '', expiryDate: '', paidPacks: '', bonusPacks: '', unitCostPerPack: '', discountPercent: '', manufactureDate: '', shelfLifeOverrideReason: '',
});

/** Zero is what an empty input means. */
const amountText = (value: number) => (value === 0 ? '' : String(value));

export const receiptValues = (r: Receipt | undefined, today: string, language: Language, nameOf: (line: ReceiptLine) => string): ReceiptValues => ({
  supplier: r ? { id: r.supplier.id, label: localName(r.supplier, language) } : null,
  supplierDeliveryNoteNumber: asText(r?.supplierDeliveryNoteNumber),
  supplierInvoiceReference: asText(r?.supplierInvoiceReference),
  supplierDeliveryDate: r?.supplierDeliveryDate ?? today,
  notes: asText(r?.notes),
  lines: (r?.lines ?? []).map((l) => ({
    key: l.id,
    medicineId: l.medicine.id,
    medicineName: nameOf(l),
    batchNumber: l.batchNumber,
    expiryDate: showExpiry(l.expiryDate),
    paidPacks: amountText(l.paidPacks),
    bonusPacks: amountText(l.bonusPacks),
    unitCostPerPack: amountText(l.unitCostPerPack),
    discountPercent: amountText(l.discountPercent),
    manufactureDate: asText(l.manufactureDate),
    shelfLifeOverrideReason: asText(l.shelfLifeOverrideReason),
  })),
});

/** A new receipt for an order: supplier and what is still to come. Batches and expiry dates are only on the packs. */
export const orderedValues = (order: ReceivableOrder, language: Language, nameOf: (line: ReceivableOrder['lines'][number]) => string): Pick<ReceiptValues, 'supplier' | 'lines'> => ({
  supplier: { id: order.supplier.id, label: localName(order.supplier, language) },
  lines: order.lines
    .filter((l) => l.outstandingPacks > 0)
    .map((l) => ({
      ...newLine(l.medicine.id, nameOf(l)),
      paidPacks: String(l.outstandingPacks),
      bonusPacks: amountText(Math.max(l.expectedBonusPacks - l.receivedBonusPacks, 0)),
      unitCostPerPack: String(l.expectedUnitCostPerPack),
    })),
});

export const receiptBody = ({ supplier, lines, ...header }: ReceiptValues) => ({
  ...header,
  supplierId: supplier?.id,
  lines: lines.map(({ key: _key, medicineName: _name, ...l }) => ({
    ...l,
    paidPacks: Number(l.paidPacks),
    bonusPacks: Number(l.bonusPacks),
    unitCostPerPack: l.unitCostPerPack || '0', // stays text, so it never becomes a floating point number
    discountPercent: l.discountPercent || '0',
    manufactureDate: orNull(l.manufactureDate),
  })),
});

export const SERVER_NAMES = { supplierId: 'supplier' };

/** Inventory names the medicine and the batch it refuses; this names their line too, so that the form can show it there. */
export function withLine(error: unknown, lines: ReceiptValues['lines']): unknown {
  if (!(error instanceof ApiError) || !error.code.startsWith('INVENTORY.') || Object.keys(error.fieldErrors).length > 0) return error;
  const { medicineId, batchNumber } = error.extensions as { medicineId?: string; batchNumber?: string };
  const line = lines.findIndex((l) => l.medicineId === medicineId && (batchNumber === undefined || toWesternDigits(l.batchNumber).trim().toUpperCase() === batchNumber.toUpperCase()));
  if (line < 0) return error;
  const field = error.code === 'INVENTORY.BATCH_EXPIRY_MISMATCH' ? 'expiryDate' : 'medicineId';
  return new ApiError(error.status, error.code, error.message, error.traceId, { [`lines[${line}].${field}`]: [error.code] }, error.extensions);
}
