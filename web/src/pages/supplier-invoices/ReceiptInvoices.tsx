import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import type { Page } from '../../ui/DataTable';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { invoicesKey, invoicesPath, type InvoiceListItem } from './invoices';
import { InvoiceTable } from './InvoiceTable';

/** The supplier invoices with a line of a goods receipt; the receipt can be reversed only when all of them are cancelled. */
export function ReceiptInvoices({ branchId, receiptId }: { branchId: string; receiptId: string }) {
  const { t } = useTranslation('supplierInvoices');
  const invoices = useQuery({
    queryKey: [...invoicesKey(branchId), 'list', { goodsReceiptId: receiptId }],
    queryFn: () => apiFetch<Page<InvoiceListItem>>(withQuery(invoicesPath(branchId), { goodsReceiptId: receiptId, pageSize: 100 })),
    staleTime: 0,
  });
  return (
    <Section title={t('ofReceipt')}>
      <QueryView query={invoices}>{(page) => <InvoiceTable branchId={branchId} caption={t('ofReceipt')} empty={t('notInvoiced')} invoices={page.items} />}</QueryView>
    </Section>
  );
}
