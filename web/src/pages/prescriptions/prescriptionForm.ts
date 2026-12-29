import { z } from 'zod';
import { asText, orNull, wholeOrNull, wholeText } from '../../lib/fields';
import { dayIn } from '../../lib/format';
import { prescriberFields } from './prescribers';
import { ROUTES, UNITS, type PrescriptionItem } from './prescriptions';

const choice = z.object({ id: z.string(), label: z.string() }).nullable();
/** Checks this rule too when other fields are wrong, so the user sees every mistake at once. */
const always = { when: () => true };

const itemSchema = z
  .object({
    kind: z.enum(['medicine', 'text']),
    medicine: choice,
    freeTextMedicineName: z.string(),
    prescribedQuantity: wholeText(1, 9999, 'PRESCRIPTIONS.QUANTITY_INVALID').refine((v) => v !== '', 'COMMON.REQUIRED'),
    prescribedUnit: z.enum(UNITS),
    dosage: z.string(),
    frequency: z.string(),
    durationDays: wholeText(1, 365),
    route: z.enum(['', ...ROUTES]),
    instructions: z.string(),
  })
  .refine((v) => v.kind === 'text' || v.medicine !== null, { path: ['medicine'], message: 'COMMON.REQUIRED', ...always })
  .refine((v) => v.kind === 'medicine' || v.freeTextMedicineName.trim().length >= 2, { path: ['freeTextMedicineName'], message: 'COMMON.REQUIRED', ...always });
export type ItemValues = z.infer<typeof itemSchema>;

/** One item in a dialog or all items of a new prescription: both have rows, so both use the same fields. */
export const MAX_ITEMS = 30;
export const itemsSchema = z.object({ items: z.array(itemSchema).max(MAX_ITEMS, 'PRESCRIPTIONS.ITEM_LIMIT_REACHED') });
export type ItemsForm = z.infer<typeof itemsSchema>;

export const emptyItem: ItemValues = {
  kind: 'medicine', medicine: null, freeTextMedicineName: '', prescribedQuantity: '', prescribedUnit: 'Pack', dosage: '', frequency: '', durationDays: '', route: '', instructions: '',
};

export const itemValues = (i: PrescriptionItem, medicineName: string): ItemValues => ({
  kind: i.medicineId ? 'medicine' : 'text',
  medicine: i.medicineId ? { id: i.medicineId, label: medicineName } : null,
  freeTextMedicineName: i.medicineId ? '' : asText(i.freeTextMedicineName),
  prescribedQuantity: asText(i.prescribedQuantity),
  prescribedUnit: i.prescribedUnit,
  dosage: asText(i.dosage),
  frequency: asText(i.frequency),
  durationDays: asText(i.durationDays),
  route: i.route ?? '',
  instructions: asText(i.instructions),
});

export const itemBody = ({ kind, medicine, freeTextMedicineName, prescribedQuantity, durationDays, route, ...rest }: ItemValues) => ({
  ...rest,
  medicineId: kind === 'medicine' ? (medicine?.id ?? null) : null,
  freeTextMedicineName: kind === 'text' ? freeTextMedicineName : null,
  prescribedQuantity: Number(prescribedQuantity),
  durationDays: wholeOrNull(durationDays),
  route: orNull(route),
});

/** The fields that can also be changed later. Today and the days a prescription is valid decide which dates are possible. */
const headerFields = (timeZone: string, validityDays: number) => ({
  patient: choice,
  prescriber: choice,
  prescriptionDate: z
    .string()
    .min(1, 'COMMON.REQUIRED')
    .refine((v) => v <= dayIn(timeZone), 'PRESCRIPTIONS.DATE_IN_FUTURE')
    .refine((v) => v === '' || v >= dayIn(timeZone, -validityDays), 'PRESCRIPTIONS.ALREADY_EXPIRED'),
  notes: z.string(),
  refillsAllowed: wholeText(0, 11),
});

export const headerSchema = (timeZone: string, validityDays: number) =>
  z.object(headerFields(timeZone, validityDays)).refine((v) => v.prescriber !== null, { path: ['prescriber'], message: 'COMMON.REQUIRED', ...always });
export type HeaderForm = z.infer<ReturnType<typeof headerSchema>>;

export const newPrescriptionSchema = (timeZone: string, validityDays: number) =>
  z
    .object({ ...headerFields(timeZone, validityDays), prescriberKind: z.enum(['known', 'new']), newPrescriber: z.object(prescriberFields), ...itemsSchema.shape })
    .refine((v) => v.prescriberKind === 'new' || v.prescriber !== null, { path: ['prescriber'], message: 'COMMON.REQUIRED', ...always })
    .refine((v) => v.prescriberKind === 'known' || v.newPrescriber.fullName.trim().length >= 2, { path: ['newPrescriber', 'fullName'], message: 'PRESCRIPTIONS.PRESCRIBER_NAME_REQUIRED', ...always });

/** Sent only while the pharmacy allows refills; otherwise the prescription keeps what it has. */
export const refillsBody = (allowed: boolean, refills: string) => (allowed ? { refillsAllowed: Number(refills) } : {});

/** Names the server uses for fields of these forms. */
export const SERVER_NAMES = { patientId: 'patient', prescriberId: 'prescriber', prescriber: 'newPrescriber', medicineId: 'medicine' };

/** The same for the only item of a dialog, whose fields have no path on the server. */
export const ITEM_SERVER_NAMES = { ...Object.fromEntries(Object.keys(emptyItem).map((name) => [name, `items.0.${name}`])), medicineId: 'items.0.medicine' };
