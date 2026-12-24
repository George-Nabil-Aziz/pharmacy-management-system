import { z } from 'zod';
import { toWesternDigits } from '../../lib/format';

/** Same list as ProfileRules.Governorates on the server. */
export const GOVERNORATES = [
  'Alexandria', 'Aswan', 'Asyut', 'Beheira', 'Beni Suef', 'Cairo', 'Dakahlia', 'Damietta', 'Faiyum', 'Gharbia', 'Giza', 'Ismailia', 'Kafr El Sheikh', 'Luxor',
  'Matrouh', 'Minya', 'Monufia', 'New Valley', 'North Sinai', 'Port Said', 'Qalyubia', 'Qena', 'Red Sea', 'Sharqia', 'Sohag', 'South Sinai', 'Suez',
];

export const optional = (max: number, code: string) => z.string().trim().max(max, code);
export const digits = z.string().transform((v) => toWesternDigits(v).replace(/\s/g, ''));
const text = (min: number, max: number, code: string) => z.string().trim().min(1, 'COMMON.REQUIRED').min(min, code).max(max, code);

/** Fields the organization and the branch have in common, with the rules of the server. */
export const contactFields = {
  nameAr: text(2, 150, 'ORG.NAME_INVALID'),
  nameEn: text(2, 150, 'ORG.NAME_INVALID'),
  governorate: z.string().min(1, 'COMMON.REQUIRED'),
  city: text(2, 100, 'ORG.ADDRESS_INVALID'),
  addressLine: text(5, 250, 'ORG.ADDRESS_INVALID'),
  phone: digits.refine((v) => /^(\+20|0)(1[0125]\d{8}|[2-9]\d{7,8})$/.test(v), 'ORG.PHONE_INVALID'),
  email: z.string().trim().max(254, 'ORG.EMAIL_INVALID'),
};
export type ContactField = keyof typeof contactFields;

/** Empty text for the values that are not set, which is what inputs show. */
export function filled<K extends string>(record: { [P in K]: string | null }, names: K[]): Record<K, string> {
  return Object.fromEntries(names.map((n) => [n, record[n] ?? ''])) as Record<K, string>;
}
