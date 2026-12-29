import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { DataTable } from '../../ui/DataTable';
import { Section } from '../../ui/Section';
import { showExpiry } from '../receipts/receipts';
import type { DispensingRecord, Prescription } from './prescriptions';
import { medicineText, useItemName } from './useItemName';

/** What was dispensed at each visit, and taken back by voided sales (US-08-09-AC2, US-08-14). */
export function DispensingRecords({ prescription: p }: { prescription: Prescription }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const entityPath = useEntityPath();
  const name = useItemName();
  const names = useMedicineNames();
  if (p.dispensingRecords.length === 0) return null;
  return (
    <Section title={t('dispensing.title')}>
      <DataTable
        caption={t('dispensing.title')}
        rows={p.dispensingRecords}
        empty=""
        columns={[
          ...(p.refillsAllowed > 0
            ? [{ header: t('dispensing.fill'), cell: (r: DispensingRecord) => (r.fillNumber === 0 ? t('dispensing.firstFill') : t('dispensing.refillNumber', { number: formatNumber(r.fillNumber, format) })) }]
            : []),
          { header: t('history.date'), cell: (r) => <bdi>{formatDateTime(r.dispensedAt, format)}</bdi> },
          {
            header: t('item.medicineColumn'),
            cell: (r) => {
              const item = p.items.find((i) => i.id === r.prescriptionItemId);
              const substitute = item?.substitutions.find((s) => s.id === r.substitutionId);
              if (!item) return null;
              if (!substitute) return <bdi>{name(item)}</bdi>;
              return (
                <>
                  <bdi>{medicineText(substitute, names)}</bdi>
                  <p className="text-sm text-muted">
                    {t('substitution.insteadOf')} <bdi>{name(item)}</bdi>
                  </p>
                </>
              );
            },
          },
          {
            header: t('dispensing.batch'),
            cell: (r) => (
              <>
                <bdi dir="ltr">{r.batchNumber}</bdi> · <bdi dir="ltr">{showExpiry(r.expiryDate)}</bdi>
              </>
            ),
          },
          {
            header: t('dispensing.quantity'),
            numeric: true,
            cell: (r) => (
              <>
                <bdi dir="ltr">{formatNumber(r.quantityBaseUnits, format)}</bdi>
                {r.reversesDispensingRecordId && <p className="text-sm">{t('dispensing.voided')}</p>}
              </>
            ),
          },
          {
            header: t('dispensing.sale'),
            cell: (r) => {
              const path = entityPath({ type: 'Sale', id: r.saleId }, p.branchId);
              const number = <bdi dir="ltr">{r.saleNumber}</bdi>;
              return (
                <>
                  {path ? (
                    <Link to={path} className="text-accent underline">
                      {number}
                    </Link>
                  ) : (
                    number
                  )}
                  {r.returnNumbers.length > 0 && !r.reversesDispensingRecordId && (
                    <p className="text-sm">
                      {t('dispensing.returned')} <bdi dir="ltr">{r.returnNumbers.join(', ')}</bdi>
                    </p>
                  )}
                </>
              );
            },
          },
          { header: t('dispensing.by'), cell: (r) => <bdi>{r.pharmacistName}</bdi> },
        ]}
      />
    </Section>
  );
}
