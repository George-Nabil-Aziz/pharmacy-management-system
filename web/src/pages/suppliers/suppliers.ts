import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { asText, decimalText, orNull, requiredText, wholeText } from '../../lib/fields';
import { localName } from '../../lib/localName';
import type { Language } from '../../stores/preferences';
import type { Choice } from '../../ui/Combobox';
import type { Page } from '../../ui/DataTable';

export const SUPPLIERS = ['org', 'suppliers'];

export interface Contact {
  id: string;
  name: string;
  jobTitle: string | null;
  phone: string | null;
  email: string | null;
  notes: string | null;
  isPrimary: boolean;
  eTag: string;
}

export interface Supplier {
  id: string;
  code: string;
  nameAr: string | null;
  nameEn: string | null;
  taxRegistrationNumber: string | null;
  commercialRegistrationNumber: string | null;
  paymentTermsDays: number;
  /** Missing when there is no limit, and for those who may not see the supplier accounts. */
  creditLimit?: number;
  phone: string | null;
  email: string | null;
  address: string | null;
  notes: string | null;
  status: 'Active' | 'Inactive';
  deactivatedAt: string | null;
  deactivationReason: string | null;
  /** Only in the answer for one supplier. */
  contacts?: Contact[];
}

/** Search of the active suppliers for a Combobox; for a filter also of the inactive ones. */
export const supplierChoices = (language: Language, status: 'Active' | '' = 'Active') => ({
  queryKey: [...SUPPLIERS, 'choices', language, status],
  load: async (id: string) => localName(await apiFetch<Supplier>(`/suppliers/${id}`), language),
  search: async (search: string): Promise<Choice[]> =>
    (await apiFetch<Page<Supplier>>(withQuery('/suppliers', { search, status, pageSize: 20 }))).items.map((s) => ({ id: s.id, label: localName(s, language) })),
});

/** Reason of a change of the status, and of the reversal of a goods receipt. */
export const REASON = { min: 10, max: 500, code: 'PROCUREMENT.REASON_REQUIRED' };

const TERMS = 'PROCUREMENT.SUPPLIER_TERMS_INVALID';

/** The rules of SupplierInput that need no look-up; phone, e-mail and tax number are checked by the server. */
export const supplierSchema = z
  .object({
    nameAr: z.string(),
    nameEn: z.string(),
    code: z.string(),
    phone: z.string(),
    email: z.string(),
    address: z.string(),
    taxRegistrationNumber: z.string(),
    commercialRegistrationNumber: z.string(),
    paymentTermsDays: wholeText(0, 365, TERMS),
    creditLimit: decimalText(2, TERMS),
    notes: z.string(),
  })
  .refine((v) => v.nameAr.trim() !== '' || v.nameEn.trim() !== '', { path: ['nameAr'], message: 'PROCUREMENT.SUPPLIER_NAME_REQUIRED' });
export type SupplierValues = z.infer<typeof supplierSchema>;

export const supplierValues = (s?: Supplier): SupplierValues => ({
  nameAr: asText(s?.nameAr),
  nameEn: asText(s?.nameEn),
  code: asText(s?.code),
  phone: asText(s?.phone),
  email: asText(s?.email),
  address: asText(s?.address),
  taxRegistrationNumber: asText(s?.taxRegistrationNumber),
  commercialRegistrationNumber: asText(s?.commercialRegistrationNumber),
  paymentTermsDays: asText(s?.paymentTermsDays ?? 0),
  creditLimit: asText(s?.creditLimit),
  notes: asText(s?.notes),
});

export const supplierBody = ({ creditLimit, paymentTermsDays, ...rest }: SupplierValues) => ({ ...rest, paymentTermsDays: Number(paymentTermsDays), creditLimit: orNull(creditLimit) });

export const contactSchema = z.object({ name: requiredText, jobTitle: z.string(), phone: z.string(), email: z.string(), notes: z.string(), isPrimary: z.boolean() });
