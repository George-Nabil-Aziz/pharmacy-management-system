import type { ROUTES } from '../prescriptions/prescriptions';
import type { Language } from '../../stores/preferences';

export const LABEL_LANGUAGES = ['ar', 'en', 'both'] as const;
export type LabelLanguage = (typeof LABEL_LANGUAGES)[number];

/** A medicine that was dispensed, with its dose as it was registered (US-08-18). */
export interface DoseLabel {
  itemId: string;
  medicineId: string;
  medicineNameEn: string;
  medicineNameAr: string | null;
  strengthText: string | null;
  /** The prescribed medicine, when a substitute was given. */
  insteadOf: { nameEn: string; nameAr: string | null; strengthText: string | null } | null;
  dosage: string | null;
  frequency: string | null;
  route: (typeof ROUTES)[number] | null;
  instructions: string | null;
  quantityBaseUnits: number;
  baseUnitNameEn: string;
  baseUnitNameAr: string | null;
  prescriptionNumber: string;
  /** Null for a prescription without a patient. */
  patientName: string | null;
}

export interface DoseLabelSheet {
  saleId: string;
  invoiceNumber: string;
  language: LabelLanguage;
  widthMm: number;
  heightMm: number;
  dispensedOn: string;
  branchNameAr: string;
  branchNameEn: string | null;
  branchPhone: string | null;
  labels: DoseLabel[];
}

export const doseLabelsPage = (branchId: string, saleId: string) => `/b/${branchId}/sales/${saleId}/labels`;

export const languagesOf = (language: LabelLanguage): Language[] => (language === 'both' ? ['ar', 'en'] : [language]);

/**
 * What surely fits on a label of 50 × 30 mm, in characters: the medicine and the dose have so many lines that the rest of the
 * label keeps its place. A longer text is cut there with an ellipsis and printed in full on labels after it.
 */
export const LIMITS = {
  one: { medicine: 60, dose: 130 },
  both: { medicine: 30, dose: 62 },
};
const FULL_TEXT = 220;

/** Cuts a text between words into parts of at most `max` characters. A word that is longer is cut itself. */
export function splitText(text: string, max: number): string[] {
  const parts: string[] = [];
  let rest = text.trim();
  while (rest.length > max) {
    const space = rest.lastIndexOf(' ', max);
    const end = space > 0 ? space : max;
    parts.push(rest.slice(0, end).trim());
    rest = rest.slice(end).trim();
  }
  return rest ? [...parts, rest] : parts;
}

/** The texts of the labels that follow a label whose medicine or dose is too long; empty when everything fits. */
export function continuations(texts: { language: Language; medicine: string; dose: string }[]): { language: Language; text: string }[] {
  const limit = texts.length > 1 ? LIMITS.both : LIMITS.one;
  if (texts.every((t) => t.medicine.length <= limit.medicine && t.dose.length <= limit.dose)) return [];
  return texts.flatMap(({ language, medicine, dose }) => splitText([medicine, dose].filter(Boolean).join(' — '), FULL_TEXT).map((text) => ({ language, text })));
}
