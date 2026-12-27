import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { showExpiry } from '../receipts/receipts';
import { InspectButtons, InspectDialog, type Inspection } from './InspectDialog';
import { returnsKey, returnsPath, type InspectionItem } from './returns';

/** Returned items that wait for a pharmacist, the oldest first (US-06-24-AC1). */
export function InspectionPage() {
  const { t } = useTranslation('returns');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const nameOf = useMedicineNames();
  const { get, set } = useUrlFilters();
  const [open, setOpen] = useState<Inspection | null>(null);
  const queue = useQuery({
    queryKey: [...returnsKey(branchId), 'inspection', get('page')],
    queryFn: () => apiFetch<Page<InspectionItem>>(withQuery(`${returnsPath(branchId)}/inspection-queue`, { page: get('page') })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('inspection')} />
      <QueryView query={queue}>
        {(page) => (
          <>
            <DataTable
              caption={t('inspection')}
              rows={page.items.map((i) => ({ ...i, id: i.lineId }))}
              empty={t('inspectionEmpty')}
              columns={[
                {
                  header: t('returnedOn'),
                  cell: (i) => (
                    <>
                      <bdi>{formatDate(i.returnDate, format)}</bdi>
                      {i.isOverdue && (
                        <p>
                          <Badge tone="danger">{t('overdue', { count: i.ageDays, number: formatNumber(i.ageDays, format) })}</Badge>
                        </p>
                      )}
                    </>
                  ),
                },
                { header: t('number'), cell: (i) => <bdi dir="ltr">{i.returnNumber}</bdi> },
                { header: t('medicine'), cell: (i) => <MedicineName medicine={{ tradeNameEn: i.medicineNameEn, tradeNameAr: i.medicineNameAr }} /> },
                {
                  header: t('batch'),
                  cell: (i) => (
                    <>
                      <bdi dir="ltr">{i.batchNumber}</bdi> · <bdi dir="ltr">{showExpiry(i.expiryDate)}</bdi>
                    </>
                  ),
                },
                {
                  header: t('quantity'),
                  cell: (i) => (
                    <>
                      <bdi>{formatNumber(i.quantityBaseUnits, format)}</bdi> <bdi>{localName({ nameEn: i.baseUnitNameEn, nameAr: i.baseUnitNameAr }, format.language)}</bdi>
                    </>
                  ),
                },
                { header: t('common:actions'), cell: (i) => <InspectButtons returnId={i.returnId} lineId={i.lineId} name={nameOf({ tradeNameEn: i.medicineNameEn, tradeNameAr: i.medicineNameAr }).primary} onOpen={setOpen} /> },
              ]}
            />
            <Pagination page={page} onPage={(next) => set({ page: String(next) })} />
          </>
        )}
      </QueryView>
      {open && <InspectDialog key={`${open.lineId}${open.disposition}`} branchId={branchId} inspection={open} onClose={() => setOpen(null)} />}
    </>
  );
}
