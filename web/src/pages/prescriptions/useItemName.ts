import { useMedicineNames } from '../../lib/useMedicineNames';
import type { PrescriptionItem } from './prescriptions';

/** What an item is called in one line: its catalog medicine, or the name as it was typed. */
export function useItemName() {
  const names = useMedicineNames();
  return (i: PrescriptionItem) => (i.medicineNameEn ? [names({ tradeNameEn: i.medicineNameEn, tradeNameAr: i.medicineNameAr }).primary, i.strengthText].filter(Boolean).join(' · ') : (i.freeTextMedicineName ?? ''));
}
