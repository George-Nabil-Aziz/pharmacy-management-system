import { useInfiniteQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { apiFetchBlob } from '../../api/files';
import { useActiveBranch, useCan, useSession } from '../../auth/session';
import { formatDate, formatMoney } from '../../lib/format';
import { saveFile } from '../../lib/saveFile';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { invoicePage, paymentsPage } from '../supplier-payments/payments';
import { OpeningBalanceDialog } from './OpeningBalanceDialog';
import { Owed } from './Owed';
import { SUPPLIERS, type Supplier } from './suppliers';

interface Entry {
  id: string;
  businessDate: string;
  type: 'OpeningBalance' | 'Invoice' | 'InvoiceCancellation' | 'Payment' | 'PaymentReversal' | 'DebitNote';
  branchId: string;
  branchName: string;
  documentId: string | null;
  number: string | null;
  debit: number;
  credit: number;
  balance: number;
}

interface Statement {
  openingBalance: number;
  totalDebit: number;
  totalCredit: number;
  closingBalance: number;
  hasEntries: boolean;
  items: Entry[];
  nextCursor: string | null;
}

/** In the address, for all branches of the user together. */
const ALL = 'all';

/** What the pharmacy owes a supplier and how it came to that (US-05-20). */
export function Account({ supplier }: { supplier: Supplier }) {
  const { t } = useTranslation('supplierPayments');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const branches = useSession((s) => s.me!.branches);
  const active = useActiveBranch();
  const [canPay, canOpen, canExport, seesInvoices, seesReturns] = [
    useCan('procurement.supplier-payments.create'), useCan('procurement.supplier-ledger.manage'), useCan('reports.export'), useCan('procurement.supplier-invoices.read'), useCan('procurement.supplier-returns.read'),
  ];
  const { get, set } = useUrlFilters();
  const chosen = get('branch') || (active?.id ?? ALL);
  const branchId = chosen === ALL ? '' : chosen;
  const [opening, setOpening] = useState(false);
  const [opened, setOpened] = useState(false);
  const filters = { branchId, from: get('from'), to: get('to') };
  const path = `/suppliers/${supplier.id}/ledger`;
  const query = useInfiniteQuery({
    queryKey: [...SUPPLIERS, 'ledger', supplier.id, filters],
    queryFn: ({ pageParam }) => apiFetch<Statement>(withQuery(path, { ...filters, cursor: pageParam })),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    select: ({ pages }) => ({ ...pages[pages.length - 1], items: pages.flatMap((p) => p.items) }),
    staleTime: 0,
  });
  const download = useMutation({
    mutationFn: async () => saveFile(await apiFetchBlob(withQuery(path, { ...filters, format: 'csv', lang: format.language })), `supplier-statement-${supplier.code}.csv`),
  });
  const pageOf = (e: Entry) => {
    if (e.type === 'Payment' || e.type === 'PaymentReversal') return `${paymentsPage(e.branchId)}/${e.documentId}`;
    if (e.type === 'DebitNote') return seesReturns ? `/b/${e.branchId}/procurement/supplier-returns/${e.documentId}` : null;
    return e.type !== 'OpeningBalance' && seesInvoices ? invoicePage(e.branchId, e.documentId!) : null;
  };
  const amount = (value: number) => value > 0 && <bdi className="whitespace-nowrap">{formatMoney(value, format)}</bdi>;
  return (
    <Section
      title={t('accountTitle')}
      actions={
        <>
          {canExport && query.data?.hasEntries && (
            <Button variant="secondary" busy={download.isPending} onClick={() => download.mutate()}>
              {t('downloadStatement')}
            </Button>
          )}
          {canOpen && branchId && query.data?.hasEntries === false && (
            <Button variant="secondary" onClick={() => setOpening(true)}>
              {t('opening.record')}
            </Button>
          )}
          {branchId && (
            <ButtonLink variant="secondary" to={`${paymentsPage(branchId)}?supplierId=${supplier.id}`}>
              {t('title')}
            </ButtonLink>
          )}
          {canPay && branchId && <ButtonLink to={`${paymentsPage(branchId)}/new?supplierId=${supplier.id}`}>{t('new')}</ButtonLink>}
        </>
      }
    >
      <div className="mb-4 grid items-start gap-4 sm:grid-cols-3">
        {branches.length > 1 && (
          <SelectField label={t('branch')} value={chosen} onChange={(e) => set({ branch: e.target.value })}>
            {branches.map((b) => (
              <option key={b.id} value={b.id}>
                {b.name}
              </option>
            ))}
            <option value={ALL}>{t('allBranches')}</option>
          </SelectField>
        )}
        <TextField label={t('from')} type="date" max={filters.to} value={filters.from} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" min={filters.from} value={filters.to} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <div className="mb-4 space-y-3 empty:hidden">
        {opened && <Alert>{t('messages.opened')}</Alert>}
        <ErrorAlert error={download.error} />
      </div>
      <QueryView query={query}>
        {(statement) => (
          <>
            <div className="mb-4">
              <Facts
                items={[
                  ...(filters.from ? [{ label: t('before'), value: <Owed value={statement.openingBalance} /> }] : []),
                  { label: t(filters.to ? 'after' : 'balanceNow'), value: <strong role="status"><Owed value={statement.closingBalance} /></strong> },
                ]}
              />
            </div>
            <DataTable
              caption={t('accountTitle')}
              rows={statement.items}
              empty={t(statement.hasEntries ? 'noEntriesInPeriod' : 'noEntries')}
              totalLabel={t('periodTotal')}
              columns={[
                { header: t('date'), cell: (e) => <bdi>{formatDate(e.businessDate, format)}</bdi> },
                { header: t('entry'), cell: (e) => t(`types.${e.type}`) },
                {
                  header: t('document'),
                  cell: (e) => {
                    const to = pageOf(e);
                    const number = <bdi dir={e.documentId ? 'ltr' : undefined}>{e.number}</bdi>;
                    return to ? (
                      <Link to={to} className="whitespace-nowrap text-accent underline">
                        {number}
                      </Link>
                    ) : (
                      number
                    );
                  },
                },
                ...(branchId ? [] : [{ header: t('branch'), cell: (e: Entry) => <bdi>{e.branchName}</bdi> }]),
                { header: t('debit'), numeric: true, cell: (e) => amount(e.debit), total: amount(statement.totalDebit) },
                { header: t('credit'), numeric: true, cell: (e) => amount(e.credit), total: amount(statement.totalCredit) },
                { header: t('balance'), numeric: true, cell: (e) => <Owed value={e.balance} /> },
              ]}
            />
            <LoadMore query={query} />
          </>
        )}
      </QueryView>
      {opening && (
        <OpeningBalanceDialog
          supplierId={supplier.id}
          branchId={branchId}
          onClose={() => setOpening(false)}
          onSaved={() => {
            setOpening(false);
            setOpened(true);
            void queries.invalidateQueries({ queryKey: [...SUPPLIERS, 'ledger', supplier.id] });
          }}
        />
      )}
    </Section>
  );
}
