import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable, Pagination, type Column, type Page } from '../../ui/DataTable';
import { prescriptionsPage, type PrescriptionListItem } from './prescriptions';
import { PrescriptionStatus } from './PrescriptionStatus';

/** One page of prescriptions, without anything about their medicines (US-08-09). */
export function PrescriptionTable({ page, onPage, showPatient = true }: { page: Page<PrescriptionListItem>; onPage: (page: number) => void; showPatient?: boolean }) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const patient: Column<PrescriptionListItem> = { header: t('patient'), cell: (p) => (p.patientName ? <bdi>{p.patientName}</bdi> : <span className="text-muted">{t('noPatient')}</span>) };
  return (
    <>
      <DataTable
        caption={t('title')}
        rows={page.items}
        empty={t('empty')}
        columns={[
          {
            header: t('number'),
            cell: (p) => (
              <Link to={`${prescriptionsPage(p.branchId)}/${p.id}`} className="whitespace-nowrap text-accent underline">
                <bdi dir="ltr">{p.number}</bdi>
              </Link>
            ),
          },
          { header: t('prescriptionDate'), cell: (p) => <bdi>{formatDate(p.prescriptionDate, format)}</bdi> },
          { header: t('common:status'), cell: (p) => <PrescriptionStatus status={p.status} /> },
          ...(showPatient ? [patient] : []),
          { header: t('prescriber'), cell: (p) => <bdi>{p.prescriberName}</bdi> },
          { header: t('itemCount'), numeric: true, cell: (p) => formatNumber(p.itemCount, format) },
          { header: t('remainingItemCount'), numeric: true, cell: (p) => formatNumber(p.remainingItemCount, format) },
        ]}
      />
      <Pagination page={page} onPage={onPage} />
    </>
  );
}
