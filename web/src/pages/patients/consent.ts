export const PURPOSES = ['MedicalDataStorage', 'Notifications'] as const;
export const METHODS = ['Verbal', 'Written', 'Electronic'] as const;
export type Purpose = (typeof PURPOSES)[number];
export type Status = 'Granted' | 'Withdrawn';

export interface ConsentHistory {
  /** Null when the patient was never asked. */
  effective: Record<Purpose, Status | null>;
  items: { id: string; purpose: Purpose; status: Status; method: (typeof METHODS)[number] | 'SystemMerge'; note: string | null; recordedByName: string; recordedAt: string }[];
}
