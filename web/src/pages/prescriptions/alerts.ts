import type { SEVERITIES } from '../patients/allergy';

/** An allergy of the patient that concerns the medicine of an item (US-08-17). */
export interface PrescriptionAlert {
  itemId: string;
  medicineId: string;
  alertKey: string;
  allergenDescription: string;
  allergenDescriptionAr: string | null;
  /** Null, like the reaction, for users who may not read medical data. */
  severity: (typeof SEVERITIES)[number] | null;
  reaction: string | null;
  acknowledgement: { reason: string; by: string; at: string } | null;
}

export interface PrescriptionAlerts {
  status: 'Checked' | 'NoPatient' | 'Unavailable';
  /** Block: the sale is refused although the alert was acknowledged. */
  mode: 'Warn' | 'Block' | null;
  alerts: PrescriptionAlert[];
  unmatchedFreeTextAllergyCount: number;
  medicinesWithoutIngredients: string[];
}

export const OVERRIDE_REASON = { min: 10, max: 500, code: 'PRESCRIPTIONS.OVERRIDE_REASON_REQUIRED' };
