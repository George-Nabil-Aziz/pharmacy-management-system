import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { CheckboxField, SearchField, SelectField, TextField } from '../../ui/Field';
import { FilterCombobox } from '../../ui/FilterCombobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { supplierChoices } from '../suppliers/suppliers';
import { METHODS, paymentsKey, paymentsPage, paymentsPath, STATUSES, type PaymentListItem } from './payments';
import { PaymentStatus } from './PaymentStatus';

const FILTERS = ['supplierId', 'method', 'status', 'number', 'withCredit', 'from', 'to', 'page'];

/** The payments of a branch to its suppliers, newest first (US-05-18). */
export function PaymentsPage() {
  const { t } = useTranslation('supplierPayments');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canPay = useCan('procurement.supplier-payments.create');
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const payments = useQuery({
    queryKey: [...paymentsKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<PaymentListItem>>(withQuery(paymentsPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')}>{canPay && <ButtonLink to={`${paymentsPage(branchId)}/new`}>{t('new')}</ButtonLink>}</PageHeader>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <FilterCombobox name="supplierId" label={t('supplier')} {...supplierChoices(format.language, '')} />
        <SearchField label={t('searchNumber')} value={get('number')} onSearch={(number) => set({ number })} />
        <SelectField label={t('method')} value={get('method')} onChange={(e) => set({ method: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {METHODS.map((m) => (
            <option key={m} value={m}>
              {t(`methods.${m}`)}
            </option>
          ))}
        </SelectField>
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        <TextField label={t('from')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
        <CheckboxField label={t('withCredit')} checked={get('withCredit') === 'true'} onChange={(e) => set({ withCredit: e.target.checked ? 'true' : '' })} />
      </div>
      <QueryView query={payments}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (p) => (
                    <Link to={`${paymentsPage(branchId)}/${p.id}`} className="whitespace-nowrap text-accent underline">
                      <bdi dir="ltr">{p.number}</bdi>
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (p) => <PaymentStatus status={p.status} /> },
                { header: t('supplier'), cell: (p) => <bdi>{localName(p.supplier, format.language)}</bdi> },
                { header: t('paymentDate'), cell: (p) => <bdi>{formatDate(p.paymentDate, format)}</bdi> },
                { header: t('method'), cell: (p) => t(`methods.${p.method}`) },
                { header: t('amount'), numeric: true, cell: (p) => <bdi>{formatMoney(p.amount, format)}</bdi> },
                { header: t('unallocated'), numeric: true, cell: (p) => p.unallocatedAmount > 0 && <bdi>{formatMoney(p.unallocatedAmount, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
