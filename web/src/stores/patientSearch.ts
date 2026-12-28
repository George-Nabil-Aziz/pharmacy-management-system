import { create } from 'zustand';

export interface PatientSearch {
  text: string;
  includeInactive?: boolean;
  page?: number;
}

/**
 * What was typed in the search of patients, for Back. Names and phone numbers do not belong in the browser, so an entry of its
 * history holds only a key of this store; a page load or the sign-out forgets the searches.
 */
export const usePatientSearches = create<Record<string, PatientSearch>>(() => ({}));

export const keepSearch = (key: string, search: PatientSearch) => usePatientSearches.setState({ [key]: search });

/** At the end of the session. */
export const forgetSearches = () => usePatientSearches.setState({}, true);
