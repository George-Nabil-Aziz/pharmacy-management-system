import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { formatDate, formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import type { Sale } from '../sales/sales';
import { SaleStatus } from '../sales/SaleStatus';
import { NumberLink } from './NumberLink';
import { PATIENTS } from './patients';

interface Purchase {
  id: string;
  saleNumber: string;
  date: string;
  branchId: string;
  branchName: string | null;
  totalAmount: number;
  status: Sale['status'];
}

/** Sales to the patient in the branches of the user, without the medicines (US-07-10). */
export function PurchaseHistory({ patientId }: { patientId: string }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const [page, setPage] = useState(1);
  const purchases = useQuery({
    queryKey: [...PATIENTS, 'purchases', patientId, page],
    queryFn: () => apiFetch<Page<Purchase>>(withQuery(`/patients/${patientId}/purchase-history`, { page, pageSize: 10 })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <Section title={t('history.purchases')}>
      <QueryView query={purchases}>
        {(rows) => (
          <>
            <DataTable
              caption={t('history.purchases')}
              rows={rows.items}
              empty={t('history.noPurchases')}
              columns={[
                { header: t('history.sale'), cell: (s) => <NumberLink to={`/b/${s.branchId}/sales/${s.id}`} number={s.saleNumber} /> },
                { header: t('date'), cell: (s) => <bdi>{formatDate(s.date, format)}</bdi> },
                { header: t('history.branch'), cell: (s) => <bdi>{s.branchName}</bdi> },
                { header: t('common:status'), cell: (s) => <SaleStatus status={s.status} /> },
                { header: t('history.total'), numeric: true, cell: (s) => <bdi>{formatMoney(s.totalAmount, format)}</bdi> },
              ]}
            />
            <Pagination page={rows} onPage={setPage} />
          </>
        )}
      </QueryView>
    </Section>
  );
}
