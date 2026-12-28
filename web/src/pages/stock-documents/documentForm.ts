import { z } from 'zod';
import { ApiError } from '../../api/client';
import { asText, orNull } from '../../lib/fields';
import { toWesternDigits } from '../../lib/format';
import { readExpiry, showExpiry } from '../receipts/receipts';
import { batchName, KINDS, REASON, RECLASSIFICATION, type DocumentLine, type Kind, type Shortage, type StockDocument } from './documents';

const MAX_UNITS = 1_000_000;
const QUANTITY = 'INVENTORY.INVALID_QUANTITY';
const digits = z.string().transform((v) => toWesternDigits(v).trim());

/** One line of any of the three documents; each uses its own part of the fields. */
const lineSchema = z.object({
  /** Finds the line again after others were added or removed. */
  key: z.string(),
  medicineId: z.string(),
  medicineName: z.string(),
  /** 0 when it is not known here. */
  packSize: z.number(),
  /** Empty for a batch that is not in the system yet. */
  batchId: z.string(),
  /** The batch as the user picked it. Empty for the wrong batch of a saved reclassification, which has to be read. */
  batchName: z.string(),
  /** When the batch was picked. */
  onHand: z.number().nullable(),
  action: z.enum(['', 'Increase', 'Decrease', 'Reclassify']),
  reason: z.string(),
  batchNumber: z.string().trim(),
  expiryDate: z.string().transform((v) => readExpiry(v) ?? v.trim()),
  unitCost: digits,
  packs: digits,
  units: digits,
  price: digits,
  note: z.string().trim(),
});
export type LineValues = z.infer<typeof lineSchema>;

const baseSchema = z.object({ type: z.enum(['Damaged', 'Expired']), note: z.string().trim(), lines: z.array(lineSchema) });
export type DocumentValues = z.infer<typeof baseSchema>;

export const isNewBatch = (l: Pick<LineValues, 'batchId'>) => l.batchId === '';

const isWhole = (v: string) => /^\d{1,7}$/.test(v) && Number(v) <= MAX_UNITS;
const isAmount = (v: string) => /^\d{1,7}(\.\d{1,4})?$/.test(v);
const isPositive = (v: string) => /[1-9]/.test(v);

/** What is wrong with a line, as error codes by field; the same rules as on the server. */
function mistakes(kind: Kind, type: DocumentValues['type'], l: LineValues): Partial<Record<keyof LineValues, string>> {
  const reclassified = kind === 'adjustments' && !isNewBatch(l) && l.action === 'Reclassify';
  const wrongUnits = !isWhole(l.units) || !isPositive(l.units);
  return {
    ...(kind === 'openingBalances'
      ? { units: [l.packs, l.units].some((v) => v !== '' && !isWhole(v)) || !isPositive(l.packs + l.units) ? QUANTITY : undefined }
      : { units: wrongUnits ? QUANTITY : undefined }),
    ...(isNewBatch(l) && {
      batchNumber: /^[\p{L}\p{Nd}./-]{1,40}$/u.test(l.batchNumber) ? undefined : 'INVENTORY.BATCH_NUMBER_INVALID',
      expiryDate: readExpiry(l.expiryDate) ? undefined : 'INVENTORY.EXPIRY_DATE_INVALID',
      unitCost: isAmount(l.unitCost) || (l.unitCost === '' && kind === 'adjustments') ? undefined : 'INVENTORY.UNIT_COST_INVALID',
      price: l.price === '' || (isAmount(l.price) && isPositive(l.price)) ? undefined : 'INVENTORY.SELLING_PRICE_INVALID',
    }),
    ...(reclassified && {
      batchNumber: l.batchNumber === '' && l.expiryDate === '' ? 'INVENTORY.RECLASSIFICATION_INVALID' : undefined,
      expiryDate: l.expiryDate === '' || readExpiry(l.expiryDate) ? undefined : 'INVENTORY.EXPIRY_DATE_INVALID',
    }),
    ...(kind === 'adjustments' && {
      action: l.action === '' ? 'COMMON.REQUIRED' : undefined,
      reason: l.reason === '' && !reclassified ? 'COMMON.REQUIRED' : undefined,
    }),
    ...(((kind === 'adjustments' && l.reason === 'Other' && !reclassified) || (kind === 'writeOffs' && type === 'Damaged')) && l.note.length < REASON.min && { note: REASON.code }),
  };
}

export const documentSchema = (kind: Kind) =>
  baseSchema.superRefine((values, context) => {
    if (values.lines.length < 1 || values.lines.length > KINDS[kind].maxLines) context.addIssue({ code: 'custom', path: ['lines'], message: 'INVENTORY.DOCUMENT_LINES_INVALID' });
    values.lines.forEach((l, i) => {
      for (const [field, message] of Object.entries(mistakes(kind, values.type, l))) {
        if (message) context.addIssue({ code: 'custom', path: ['lines', i, field], message });
      }
    });
  });

export const newLine = (line: Partial<LineValues> & Pick<LineValues, 'medicineId' | 'medicineName'>): LineValues => ({
  key: crypto.randomUUID(), packSize: 0, batchId: '', batchName: '', onHand: null, action: '', reason: '', batchNumber: '', expiryDate: '', unitCost: '', packs: '', units: '', price: '', note: '', ...line,
});

export function documentValues(kind: Kind, document: StockDocument | undefined, nameOf: (l: DocumentLine) => string): DocumentValues {
  return {
    type: document?.writeOffType ?? 'Damaged',
    note: asText(document?.note),
    lines: (document?.lines ?? []).map((l) => {
      const { packSize } = l.medicine;
      const reclassified = l.direction === 'Reclassify';
      const describesBatch = l.batchId === null || reclassified;
      const packs = kind === 'openingBalances' ? Math.floor(l.quantity / packSize) : 0;
      return newLine({
        key: l.id,
        medicineId: l.medicine.id,
        medicineName: nameOf(l),
        packSize,
        batchId: asText(l.batchId),
        batchName: describesBatch ? '' : batchName(l),
        action: l.direction,
        reason: reclassified ? '' : asText(l.reasonCode),
        batchNumber: describesBatch ? l.batchNumber : '',
        expiryDate: describesBatch ? showExpiry(l.expiryDate) : '',
        unitCost: l.batchId === null ? asText(l.unitCost) : '',
        packs: packs > 0 ? String(packs) : '',
        units: packs > 0 ? asText(l.quantity % packSize || null) : String(l.quantity),
        price: asText(l.sellingPriceOverride),
        note: asText(l.note),
      });
    }),
  };
}

/** The request of the document. Costs and prices stay text, so they never become floating point numbers. */
export function documentBody(kind: Kind, { type, note, lines }: DocumentValues) {
  if (kind === 'writeOffs') return { type, note, lines: lines.map((l) => ({ batchId: l.batchId, quantity: Number(l.units), note: orNull(l.note) })) };
  const batch = (l: LineValues) => ({ medicineId: l.medicineId, batchNumber: l.batchNumber, expiry: l.expiryDate, unitCost: orNull(l.unitCost), sellingPriceOverride: orNull(l.price) });
  if (kind === 'openingBalances') return { note, lines: lines.map((l) => ({ ...batch(l), packs: Number(l.packs), units: Number(l.units) })) };
  return {
    note,
    lines: lines.map((l) => {
      const line = { quantity: Number(l.units), reasonCode: l.reason, note: orNull(l.note) };
      if (isNewBatch(l)) return { ...line, newBatch: batch(l) };
      if (l.action !== 'Reclassify') return { ...line, batchId: l.batchId, direction: l.action };
      return { ...line, batchId: l.batchId, reasonCode: RECLASSIFICATION, newBatch: { batchNumber: orNull(l.batchNumber), expiry: orNull(l.expiryDate) } };
    }),
  };
}

const FIELDS: Record<string, keyof LineValues> = { quantity: 'units', reasonCode: 'reason', direction: 'action', sellingPriceOverride: 'price', newBatch: 'batchNumber' };
const PRICE_REFUSALS: Record<string, string> = { 'INVENTORY.SELLING_PRICE_INVALID': 'INVENTORY.BATCH_PRICE_CONFLICT', 'IDENTITY.PERMISSION_DENIED': 'INVENTORY.PRICE_NOT_PERMITTED' };

/**
 * The refusal with the lines and fields of the form. Some refusals name a field of the request, others only the medicine or the
 * batch. A price was already checked here, so the server can only mean that the batch has another one, or that the user may not
 * set it.
 */

export function withLines(error: unknown, lines: LineValues[]): unknown {
  if (!(error instanceof ApiError)) return error;
  const fields: Record<string, string[]> = {};
  for (const [name, codes] of Object.entries(error.fieldErrors)) {
    const [, line, field] = /^(lines\[\d+\]\.)(?:newBatch\.)?(\w+)$/.exec(name) ?? [];
    fields[line ? line + (FIELDS[field] ?? field) : name] = codes.map((c) => PRICE_REFUSALS[c] ?? c);
  }
  const mark = (field: keyof LineValues, matches: (l: LineValues) => boolean) =>
    lines.forEach((l, i) => {
      if (matches(l)) fields[`lines[${i}].${field}`] = [error.code];
    });
  if (error.code.startsWith('INVENTORY.') && Object.keys(fields).length === 0) {
    const { medicineId, batchNumber, batchId, shortages } = error.extensions as { medicineId?: string; batchNumber?: string; batchId?: string; shortages?: Shortage[] };
    if (shortages) mark('units', (l) => shortages.some((s) => s.batchId === l.batchId));
    else if (batchId) mark('batchId', (l) => l.batchId === batchId);
    else if (medicineId && batchNumber) mark('expiryDate', (l) => l.medicineId === medicineId && toWesternDigits(l.batchNumber).toUpperCase() === batchNumber.toUpperCase());
    else if (medicineId) mark('medicineId', (l) => l.medicineId === medicineId);
  }
  return new ApiError(error.status, error.code, error.message, error.traceId, fields, error.extensions);
}
