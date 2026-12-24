import { useTranslation } from 'react-i18next';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { MedicineName } from '../../ui/MedicineName';
import type { PrescriptionItem } from './prescriptions';

/** The medicine of an item, with the text it was registered with. */
export function ItemMedicine({ item: i }: { item: PrescriptionItem }) {
  const { t } = useTranslation(['prescriptions', 'catalog']);
  return (
    <>
      {i.medicineNameEn ? <MedicineName medicine={{ tradeNameEn: i.medicineNameEn, tradeNameAr: i.medicineNameAr }} /> : <bdi>{i.freeTextMedicineName}</bdi>}
      <div className="flex flex-wrap items-center gap-2 text-sm">
        {i.strengthText && <bdi dir="ltr">{i.strengthText}</bdi>}
        {i.prescriptionClass && i.prescriptionClass !== 'OTC' && <Badge tone={i.prescriptionClass === 'Controlled' ? 'warning' : 'neutral'}>{t(`catalog:classes.${i.prescriptionClass}`)}</Badge>}
        {!i.isResolved && <Badge tone="warning">{t('item.unresolved')}</Badge>}
      </div>
      {i.isResolved && i.freeTextMedicineName && (
        <p className="text-sm text-muted">
          {t('item.writtenAs')} <bdi>{i.freeTextMedicineName}</bdi>
        </p>
      )}
    </>
  );
}

/** How the patient takes the medicine. */
export function ItemDose({ item: i }: { item: PrescriptionItem }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const facts = [
    { label: t('item.dosage'), value: i.dosage },
    { label: t('item.frequency'), value: i.frequency },
    { label: t('item.durationDays'), value: i.durationDays && formatNumber(i.durationDays, format) },
    { label: t('item.route'), value: i.route && t(`routes.${i.route}`) },
    { label: t('item.instructions'), value: i.instructions },
  ].filter((f) => f.value);
  if (facts.length === 0) return <p className="text-sm text-muted">{t('item.noDose')}</p>;
  return (
    <dl className="min-w-40 text-sm">
      {facts.map((f) => (
        <div key={f.label} className="flex flex-wrap gap-x-1">
          <dt className="text-muted">{t('label', { name: f.label })}</dt>
          <dd>
            <bdi>{f.value}</bdi>
          </dd>
        </div>
      ))}
    </dl>
  );
}

/** The prescribed quantity as it was written, and in units when packs were prescribed. */
export function ItemQuantity({ item: i }: { item: PrescriptionItem }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  return (
    <>
      <span className="whitespace-nowrap">{t('quantityOf', { quantity: formatNumber(i.prescribedQuantity, format), unit: t(`units.${i.prescribedUnit}`) })}</span>
      {i.prescribedUnit === 'Pack' && i.prescribedQuantityBaseUnits !== null && (
        <span className="block text-sm text-muted">{t('totalUnits', { quantity: formatNumber(i.prescribedQuantityBaseUnits, format) })}</span>
      )}
    </>
  );
}
