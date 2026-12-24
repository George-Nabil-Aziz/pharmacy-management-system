import { usePreferences } from '../stores/preferences';
import { medicineNames } from './format';
import { useOrganizationSetting } from './useFormatSettings';

export interface TradeNames {
  tradeNameEn: string;
  tradeNameAr?: string | null;
}

/** The two names of a medicine in the order the organization chose. */
export function useMedicineNames() {
  const language = usePreferences((s) => s.language);
  const display = useOrganizationSetting<'EnglishPrimary' | 'UiLanguagePrimary'>('MedicineNameDisplay', 'EnglishPrimary');
  return (m: TradeNames) => medicineNames({ nameEn: m.tradeNameEn, nameAr: m.tradeNameAr }, display, language);
}
