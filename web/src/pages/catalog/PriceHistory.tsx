import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { useSession } from '../../auth/session';
import { formatDateTime, formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { useUserNames } from '../users/users';
import { MEDICINES } from './catalog';

interface Entry {
  id: string;
  /** Null for the price of the organization. */
  branchId: string | null;
  changeType: 'Initial' | 'Change' | 'OverrideSet' | 'OverrideRemoved' | 'Import';
  oldPackPrice: number | null;
  newPackPrice: number | null;
  oldBaseUnitPrice: number | null;
  newBaseUnitPrice: number | null;
  reason: string | null;
  changedAt: string;
  changedBy: string;
}

export function PriceHistory({ medicineId }: { medicineId: string }) {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  const branches = useSession((s) => s.me!.branches);
  const userName = useUserNames();
  const [page, setPage] = useState(1);
  const history = useQuery({
    queryKey: [...MEDICINES, 'price-history', medicineId, page],
    queryFn: () => apiFetch<Page<Entry>>(withQuery(`/catalog/medicines/${medicineId}/price-history`, { page, pageSize: 10 })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const prices = (pack: number | null, unit: number | null) =>
    pack !== null && (
      <>
        <bdi>{formatMoney(pack, format, 4)}</bdi>
        {unit !== null && <span className="block text-sm text-muted">{t('perUnit', { price: formatMoney(unit, format, 4) })}</span>}
      </>
    );
  return (
    <Section title={t('priceHistory')}>
      <QueryView query={history}>
        {(data) => (
          <>
            <DataTable
              caption={t('priceHistory')}
              rows={data.items}
              empty={t('common:none')}
              columns={[
                { header: t('date'), cell: (e) => <bdi>{formatDateTime(e.changedAt, format)}</bdi> },
                { header: t('change'), cell: (e) => t(`changeTypes.${e.changeType}`) },
                { header: t('source'), cell: (e) => <bdi>{e.branchId ? (branches.find((b) => b.id === e.branchId)?.name ?? t('branch')) : t('organizationPrice')}</bdi> },
                { header: t('before'), numeric: true, cell: (e) => prices(e.oldPackPrice, e.oldBaseUnitPrice) },
                { header: t('after'), numeric: true, cell: (e) => prices(e.newPackPrice, e.newBaseUnitPrice) },
                { header: t('common:reason'), cell: (e) => <bdi>{e.reason}</bdi> },
                ...(userName ? [{ header: t('changedBy'), cell: (e: Entry) => <bdi>{userName(e.changedBy)}</bdi> }] : []),
              ]}
            />
            <Pagination page={data} onPage={setPage} />
          </>
        )}
      </QueryView>
    </Section>
  );
}
