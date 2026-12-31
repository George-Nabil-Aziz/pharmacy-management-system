import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { useActiveBranch } from '../../auth/session';
import { asText, digits, orNull, requiredText, wholeOrNull, wholeText } from '../../lib/fields';
import { toWesternDigits } from '../../lib/format';
import type { Choice } from '../../ui/Combobox';
import type { Page } from '../../ui/DataTable';

export const PATIENTS = ['org', 'patients'];

export interface PatientListItem {
  id: string;
  patientCode: string;
  fullName: string;
  /** Only the last four digits are visible. */
  maskedPhone: string;
  ageYears: number | null;
  status: 'Active' | 'Inactive';
}

/** Demographics only: medical data has its own requests, which are logged. */
export interface Patient {
  id: string;
  patientCode: string;
  fullName: string;
  /** Null, like every contact detail, when the patient was anonymized. */
  mobilePhone: string | null;
  email: string | null;
  addressLine: string | null;
  dateOfBirth: string | null;
  /** When only the year is known. */
  birthYear: number | null;
  ageYears: number | null;
  gender: 'Male' | 'Female' | null;
  status: 'Active' | 'Inactive' | 'Merged' | 'Anonymized';
  deactivatedAt: string | null;
  deactivationReason: string | null;
  anonymizedAt?: string | null;
  /** Missing when none is recorded or the pharmacy does not collect it. */
  nationalIdMasked?: string;
  /** Only of a file that was merged: the one to open instead (US-07-15). */
  mergedInto?: { id: string; patientCode: string };
  /** The files that were merged into this one, with their details of before. */
  mergedRecords?: MergedRecord[];
}

/** The details that two files of one person can have differently. */
export type PersonDetails = Pick<Patient, 'patientCode' | 'fullName' | 'mobilePhone' | 'email' | 'addressLine' | 'dateOfBirth' | 'birthYear' | 'gender' | 'nationalIdMasked'>;

export interface MergedRecord extends PersonDetails {
  id: string;
  mergedAt: string;
  /** Null once the patient was anonymized. */
  mergeReason: string | null;
}

/** Reason of a deactivation or of a change of an allergy. */
export const REASON = { min: 5, max: 500, code: 'PATIENTS.REASON_REQUIRED' };

/** The parameter to search with: a patient code, a phone number (whole, or its last 6 digits or more) or a name; null when it is too short. */
export function searchParams(text: string): { q: string } | { phone: string } | { code: string } | null {
  const typed = toWesternDigits(text).trim();
  if (/^pat-?\d+$/i.test(typed)) return { code: typed };
  if (/^\+?[\d\s()-]+$/.test(typed)) return typed.replace(/\D/g, '').length >= 6 ? { phone: typed } : null;
  return typed.length >= 2 ? { q: typed } : null;
}

const SEPARATOR = ' · ';

/** Search of the active patients for a Combobox. The marks around the phone number keep its order in an Arabic line. */
export const patientChoices = {
  queryKey: [...PATIENTS, 'choices'],
  load: async (id: string) => (await apiFetch<Patient>(`/patients/${id}`)).fullName,
  minLength: 2,
  search: async (text: string): Promise<Choice[]> => {
    const params = searchParams(text);
    if (!params) return [];
    const { items } = await apiFetch<Page<PatientListItem>>(withQuery('/patients', { ...params, pageSize: 20 }));
    return items.map((p) => ({ id: p.id, label: `${p.fullName}${SEPARATOR}\u2066${p.maskedPhone}\u2069` }));
  },
};

/** The name in a choice of a patient; a name never contains the separator. */
export const nameInChoice = (choice: Choice) => choice.label.split(SEPARATOR)[0];

const INVALID_BIRTH = 'PATIENTS.INVALID_BIRTH_DATE';
export const BIRTH_KINDS = ['none', 'date', 'year', 'age'] as const;

export const patientSchema = z
  .object({
    fullName: requiredText,
    mobilePhone: requiredText,
    gender: z.enum(['', 'Male', 'Female']),
    birthKind: z.enum(BIRTH_KINDS),
    dateOfBirth: z.string(),
    birthYear: wholeText(1890, 2100, INVALID_BIRTH),
    approximateAgeYears: wholeText(0, 130, INVALID_BIRTH),
    email: z.string(),
    addressLine: z.string(),
    nationalId: digits.refine((v) => v === '' || /^\d{14}$/.test(v), 'PATIENTS.INVALID_NATIONAL_ID'),
    removeNationalId: z.boolean(),
  })
  .refine((v) => v.birthKind !== 'date' || v.dateOfBirth !== '', { path: ['dateOfBirth'], message: 'COMMON.REQUIRED' })
  .refine((v) => v.birthKind !== 'year' || v.birthYear !== '', { path: ['birthYear'], message: 'COMMON.REQUIRED' })
  .refine((v) => v.birthKind !== 'age' || v.approximateAgeYears !== '', { path: ['approximateAgeYears'], message: 'COMMON.REQUIRED' });
export type PatientValues = z.infer<typeof patientSchema>;

export const patientValues = (p?: Patient): PatientValues => ({
  fullName: asText(p?.fullName),
  mobilePhone: asText(p?.mobilePhone),
  gender: p?.gender ?? '',
  birthKind: p?.dateOfBirth ? 'date' : p?.birthYear ? 'year' : 'none',
  dateOfBirth: asText(p?.dateOfBirth),
  birthYear: asText(p?.birthYear),
  approximateAgeYears: '',
  email: asText(p?.email),
  addressLine: asText(p?.addressLine),
  nationalId: '',
  removeNationalId: false,
});

/** The server takes at most one of the date, the year and the age. */
export const patientBody = ({ birthKind, dateOfBirth, birthYear, approximateAgeYears, nationalId, removeNationalId, ...rest }: PatientValues) => ({
  ...rest,
  // Left out when it does not change: the page knows only its last digits.
  ...(removeNationalId ? { nationalId: '' } : nationalId ? { nationalId } : {}),
  gender: orNull(rest.gender),
  dateOfBirth: birthKind === 'date' ? dateOfBirth : null,
  birthYear: birthKind === 'year' ? wholeOrNull(birthYear) : null,
  approximateAgeYears: birthKind === 'age' ? wholeOrNull(approximateAgeYears) : null,
});

/** Names the branch the user works in, for the access log and the consents. */
export function useBranchHeader(): { headers: Record<string, string> } {
  const branch = useActiveBranch();
  return { headers: branch ? { 'X-Branch-Id': branch.id } : {} };
}
