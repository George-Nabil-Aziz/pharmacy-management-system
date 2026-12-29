import { useMedicineNames } from '../../lib/useMedicineNames';
import type { PrescriptionItem } from './prescriptions';

/** A medicine in one line: its name and strength. */
export const medicineText = (m: Pick<PrescriptionItem, 'medicineNameAr' | 'strengthText'> & { medicineNameEn: string }, names: ReturnType<typeof useMedicineNames>) =>
  [names({ tradeNameEn: m.medicineNameEn, tradeNameAr: m.medicineNameAr }).primary, m.strengthText].filter(Boolean).join(' · ');

/** What an item is called in one line: its catalog medicine, or the name as it was typed. */
export function useItemName() {
  const names = useMedicineNames();
  return (i: PrescriptionItem) => (i.medicineNameEn ? medicineText({ ...i, medicineNameEn: i.medicineNameEn }, names) : (i.freeTextMedicineName ?? ''));
}
