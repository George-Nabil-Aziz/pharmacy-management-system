import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert } from '../../ui/Alert';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SearchField, SelectField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { supplierChoices } from '../suppliers/suppliers';
import { PeriodFilter } from './PeriodFilter';
import { receiptsKey, receiptsPage, receiptsPath, INVOICING_STATUSES, STATUSES, type ReceiptListItem } from './receipts';
import { InvoicingBadge, ReceiptStatus } from './ReceiptStatus';

const FILTERS = ['status', 'invoicingStatus', 'supplierId', 'number', 'medicineId', 'from', 'to', 'page'];

/** The goods receipts of a branch, drafts first (US-05-08). */
export function ReceiptsPage() {
  const { t } = useTranslation(['receipts', 'supplierInvoices']);
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canCreate = useCan('procurement.receipts.create');
  const seesInvoices = useCan('procurement.supplier-invoices.read');
  const message = useHistoryMessage();
  const medicines = useMedicineChoices();
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const receipts = useQuery({
    queryKey: [...receiptsKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<ReceiptListItem>>(withQuery(receiptsPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')}>
        <ButtonLink to={`/b/${branchId}/procurement/purchase-history`} variant="secondary">
          {t('history.title')}
        </ButtonLink>
        {canCreate && <ButtonLink to={`${receiptsPage(branchId)}/new`}>{t('new')}</ButtonLink>}
      </PageHeader>
      <div className="mb-4 empty:hidden">{message && <Alert>{t(`messages.${message}`)}</Alert>}</div>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <SearchField label={t('searchNumber')} value={get('number')} onSearch={(number) => set({ number })} />
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />
        <FilterCombobox name="medicineId" label={t('medicine')} {...medicines} />
        {seesInvoices && (
          <SelectField label={t('supplierInvoices:invoicing')} value={get('invoicingStatus')} onChange={(e) => set({ invoicingStatus: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {INVOICING_STATUSES.map((s) => (
              <option key={s} value={s}>
                {t(`supplierInvoices:invoicingStatuses.${s}`)}
              </option>
            ))}
          </SelectField>
        )}
        <PeriodFilter />
      </div>
      <QueryView query={receipts}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (r) => (
                    <Link to={`${receiptsPage(branchId)}/${r.id}`} className="whitespace-nowrap text-accent underline">
                      {r.number ? <bdi dir="ltr">{r.number}</bdi> : t('draftOf', { date: formatDate(r.supplierDeliveryDate, format) })}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (r) => <ReceiptStatus status={r.status} /> },
                ...(seesInvoices ? [{ header: t('supplierInvoices:invoicing'), cell: (r: ReceiptListItem) => r.invoicingStatus && <InvoicingBadge status={r.invoicingStatus} /> }] : []),
                { header: t('supplier'), cell: (r) => <bdi>{localName(r.supplier, format.language)}</bdi> },
                { header: t('order.title'), cell: (r) => <bdi dir="ltr">{r.purchaseOrderNumber}</bdi> },
                { header: t('deliveryNote'), cell: (r) => <bdi dir="ltr">{r.supplierDeliveryNoteNumber}</bdi> },
                { header: t('postedOn'), cell: (r) => r.businessDate && <bdi>{formatDate(r.businessDate, format)}</bdi> },
                { header: t('lineCount'), numeric: true, cell: (r) => formatNumber(r.lineCount, format) },
                { header: t('total'), numeric: true, cell: (r) => <bdi>{formatMoney(r.totalNetAmount, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
