import { useTranslation } from 'react-i18next';
import { hasCode } from '../../api/client';
import { NewTabLink } from './NewTabLink';

/** After "this barcode belongs to another medicine": which one. */
export function BarcodeConflict({ error }: { error: unknown }) {
  const { t } = useTranslation('catalog');
  if (!hasCode(error, 'CATALOG.BARCODE_DUPLICATE') || !error.extensions.conflictingMedicineId) return null;
  return (
    <p>
      {t('barcodeOwner')} <NewTabLink to={`/catalog/medicines/${String(error.extensions.conflictingMedicineId)}`}>{String(error.extensions.conflictingMedicineCode)}</NewTabLink>
    </p>
  );
}
