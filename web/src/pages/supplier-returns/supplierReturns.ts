import { z } from 'zod';
import { asText, wholeText } from '../../lib/fields';
import { localName } from '../../lib/localName';
import type { TradeNames } from '../../lib/useMedicineNames';
import type { Language } from '../../stores/preferences';
import type { ReceiptSupplier } from '../receipts/receipts';

export const STATUSES = ['Draft', 'Posted'] as const;
export const REASONS = ['Expired', 'NearExpiry', 'Damaged', 'Recall', 'Overstock', 'WrongItem', 'Other'] as const;

export interface ReturnMedicine extends TradeNames {
  id: string;
  code: string;
  strengthText: string | null;
  packSize: number;
  isControlled: boolean;
}

/** What goes back of one batch. Quantities are units, not packs. */
export interface ReturnLine {
  id: string;
  medicine: ReturnMedicine;
  batchId: string;
  batchNumber: string;
  expiryDate: string;
  quantity: number;
  unitCost: number;
  lineValue: number;
  /** `Manual`: the user picked the batch. */
  selectionMode: 'Fefo' | 'Manual';
}

export interface SupplierReturn {
  id: string;
  status: (typeof STATUSES)[number];
  /** Given by the posting. */
  number: string | null;
  supplier: ReceiptSupplier;
  reasonCode: (typeof REASONS)[number];
  notes: string | null;
  totalValue: number;
  postedAt: string | null;
  postedBy: string | null;
  createdAt: string;
  createdBy: string;
  /** The user wrote a part of this draft and may not post it: it contains controlled medicines. */
  needsAnotherPerson: boolean;
  lines: ReturnLine[];
}

export interface SupplierReturnListItem extends Pick<SupplierReturn, 'id' | 'status' | 'number' | 'supplier' | 'reasonCode' | 'totalValue' | 'createdAt'> {
  /** Day of the posting. */
  businessDate: string | null;
  lineCount: number;
}

/** A batch of the supplier that can go back. */
export interface EligibleBatch {
  batchId: string;
  medicine: ReturnMedicine;
  batchNumber: string;
  expiryDate: string;
  state: 'Quarantined' | 'Expired' | 'DoNotSellWindow' | null;
  available: number;
}

export const hasControlled = (r: SupplierReturn) => r.lines.some((l) => l.medicine.isControlled);

export const returnsPath = (branchId: string) => `/branches/${branchId}/supplier-returns`;
export const returnsPage = (branchId: string) => `/b/${branchId}/procurement/supplier-returns`;
export const returnsKey = (branchId: string) => [['branch', branchId], 'supplier-returns'];

export const MAX_LINES = 200;
const QUANTITY = 'PROCUREMENT.INVALID_QUANTITY';

const lineSchema = z.object({
  /** Finds the line again after others were added or removed. */
  key: z.string(),
  medicineId: z.string(),
  medicineName: z.string(),
  quantity: wholeText(1, 1_000_000, QUANTITY).refine((v) => v !== '', QUANTITY),
  /** Empty: the batches that expire first. */
  batchId: z.string(),
});
export type LineValues = z.infer<typeof lineSchema>;

export const returnSchema = z.object({
  supplier: z
    .object({ id: z.string(), label: z.string() })
    .nullable()
    .refine((v): boolean => v !== null, 'COMMON.REQUIRED'),
  reasonCode: z.string().min(1, 'COMMON.REQUIRED'),
  notes: z.string(),
  lines: z.array(lineSchema).min(1, 'PROCUREMENT.RETURN_NO_LINES').max(MAX_LINES, 'PROCUREMENT.LINE_LIMIT_EXCEEDED'),
});
export type ReturnValues = z.infer<typeof returnSchema>;

export const newLine = (medicineId: string, medicineName: string, quantity = ''): LineValues => ({ key: crypto.randomUUID(), medicineId, medicineName, quantity, batchId: '' });

/** The server keeps one line for each batch. What it took by the first-expired rule is one line of the form again. */
export function linesOf(saved: SupplierReturn | undefined, nameOf: (line: ReturnLine) => string): LineValues[] {
  const lines = new Map<string, LineValues>();
  for (const l of saved?.lines ?? []) {
    const batchId = l.selectionMode === 'Manual' ? l.batchId : '';
    const id = `${l.medicine.id}/${batchId}`;
    const quantity = Number(lines.get(id)?.quantity ?? 0) + l.quantity;
    lines.set(id, { key: id, medicineId: l.medicine.id, medicineName: nameOf(l), quantity: String(quantity), batchId });
  }
  return [...lines.values()];
}

export const returnValues = (saved: SupplierReturn | undefined, language: Language, nameOf: (line: ReturnLine) => string): ReturnValues => ({
  supplier: saved ? { id: saved.supplier.id, label: localName(saved.supplier, language) } : null,
  reasonCode: saved?.reasonCode ?? '',
  notes: asText(saved?.notes),
  lines: linesOf(saved, nameOf),
});

export const returnBody = ({ supplier, reasonCode, notes, lines }: ReturnValues) => ({
  supplierId: supplier?.id,
  reasonCode,
  notes,
  lines: lines.map((l) => ({ medicineId: l.medicineId, quantity: Number(l.quantity), batchId: l.batchId || null })),
});

/**
 * Puts everything that has expired or soon will into the lines: for each medicine the whole quantity, because that is what the
 * first-expired rule takes first. Lines that already named one of these batches are part of it. `left` counts the medicines
 * that did not fit.
 */
export function withExpiring(lines: LineValues[], batches: EligibleBatch[], nameOf: (batch: EligibleBatch) => string): { lines: LineValues[]; left: number } {
  const expiring = new Set(batches.map((b) => b.batchId));
  const result = lines.filter((l) => !expiring.has(l.batchId));
  let left = 0;
  for (const medicineId of new Set(batches.map((b) => b.medicine.id))) {
    const own = batches.filter((b) => b.medicine.id === medicineId);
    const quantity = own.reduce((sum, b) => sum + b.available, 0);
    const known = result.findIndex((l) => l.medicineId === medicineId && l.batchId === '');
    if (known >= 0) result[known] = { ...result[known], quantity: String(Math.max(quantity, Number(result[known].quantity) || 0)) };
    else if (result.length < MAX_LINES) result.push(newLine(medicineId, nameOf(own[0]), String(quantity)));
    else left++;
  }
  return { lines: result, left };
}
