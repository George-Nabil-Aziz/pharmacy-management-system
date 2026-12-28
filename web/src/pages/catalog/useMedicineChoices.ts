import { apiFetch, withQuery } from '../../api/client';
import { localized } from '../../lib/localName';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { usePreferences } from '../../stores/preferences';
import type { Choice } from '../../ui/Combobox';
import { MEDICINES, type Medicine, type MedicineListItem } from './catalog';

/** Search of the active medicines, or of all of them, by name, ingredient, code or barcode for a Combobox: `<Combobox {...useMedicineChoices()} … />`. */
export function useMedicineChoices(includeInactive = false) {
  const names = useMedicineNames();
  const language = usePreferences((s) => s.language);
  return {
    queryKey: [...MEDICINES, 'choices', language, includeInactive],
    minLength: 2,
    load: async (id: string) => names(await apiFetch<Medicine>(`/catalog/medicines/${id}`)).primary,
    search: async (q: string): Promise<Choice[]> =>
      (await apiFetch<{ items: MedicineListItem[] }>(withQuery('/catalog/medicines/search', { q, includeInactive: includeInactive ? 'true' : undefined }))).items.map((m) => ({
        id: m.id,
        label: [names(m).primary, m.strengthText, localized(m.dosageForm, language)].filter(Boolean).join(' · '),
      })),
  };
}
