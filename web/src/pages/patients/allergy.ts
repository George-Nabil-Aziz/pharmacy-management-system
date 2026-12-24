export const SEVERITIES = ['Mild', 'Moderate', 'Severe', 'Unknown'] as const;
export const SOURCES = ['PatientReported', 'PrescriberReported', 'PharmacistObserved', 'Document'] as const;
export const ALLERGY_STATUSES = ['Active', 'Inactive', 'EnteredInError'] as const;

export interface Allergy {
  id: string;
  /** Names of an active ingredient of the catalog; otherwise the substance is a text. */
  ingredientNameEn: string | null;
  ingredientNameAr: string | null;
  substanceText: string | null;
  reaction: string | null;
  severity: (typeof SEVERITIES)[number];
  source: (typeof SOURCES)[number];
  status: (typeof ALLERGY_STATUSES)[number];
  statusReason: string | null;
  recordedByName: string;
  recordedAt: string;
  eTag: string;
}

export interface PatientAllergies {
  allergyStatus: 'HasAllergies' | 'NoKnownAllergies' | 'Unknown';
  items: Allergy[];
}
