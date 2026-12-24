import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { asText } from '../../lib/fields';
import type { Choice } from '../../ui/Combobox';
import type { Page } from '../../ui/DataTable';

export interface Prescriber {
  id: string;
  fullName: string;
  specialty: string | null;
  clinicName: string | null;
  phone: string | null;
  /** Typed by staff and checked against no registry. */
  licenseNumber: string | null;
  isActive: boolean;
  eTag: string;
  /** Only in the answer to a new prescriber: the same name and phone exist already. */
  warnings?: string[];
}

export const PRESCRIBERS = ['org', 'prescribers'];

/** Search of the active prescribers for a Combobox. */
export const prescriberChoices = {
  queryKey: [...PRESCRIBERS, 'choices'],
  search: async (q: string): Promise<Choice[]> =>
    (await apiFetch<Page<Prescriber>>(withQuery('/prescribers', { q }))).items.map((p) => ({ id: p.id, label: [p.fullName, p.specialty].filter(Boolean).join(' · ') })),
};

const NAME = 'PRESCRIPTIONS.PRESCRIBER_NAME_REQUIRED';
export const prescriberFields = { fullName: z.string(), specialty: z.string(), clinicName: z.string(), phone: z.string(), licenseNumber: z.string() };
export type PrescriberValues = z.infer<z.ZodObject<typeof prescriberFields>>;
export const prescriberSchema = z.object({ ...prescriberFields, fullName: z.string().trim().min(2, NAME) });

export const prescriberValues = (p?: Prescriber): PrescriberValues => ({
  fullName: asText(p?.fullName),
  specialty: asText(p?.specialty),
  clinicName: asText(p?.clinicName),
  phone: asText(p?.phone),
  licenseNumber: asText(p?.licenseNumber),
});
