import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Combobox } from '../../ui/Combobox';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { supplierChoices, type Supplier } from '../suppliers/suppliers';
import { InvoiceEditor } from './InvoiceEditor';
import { invoicesKey, sourceOf, type Invoice, type SourceLine, type UninvoicedLines } from './invoices';

interface Props {
  branchId: string;
  /** Missing for a new invoice. */
  record?: Versioned<Invoice>;
  onCreated: (record: Versioned<Invoice>) => void;
  onFinished: (record: Versioned<Invoice>) => void;
  /** Drops what was typed and opens the newest version. */
  onReload: () => unknown;
}

/**
 * Loads what the supplier delivered and did not charge for yet, before the editor opens. A new invoice starts with its
 * supplier, or with the receipt in the address (`?supplierId=…&receiptId=…`).
 */
export function InvoiceDraft({ branchId, record, ...editor }: Props) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const [address] = useSearchParams();
  const [opened] = useState(record); // the editor stays open when a new invoice gets its own address
  const [start, setStart] = useState({ supplierId: record?.data.supplier.id ?? address.get('supplierId') ?? '', receiptId: address.get('receiptId') ?? '' });
  const { supplierId, receiptId } = start;

  const data = useQuery({
    queryKey: [...invoicesKey(branchId), 'uninvoiced', supplierId, receiptId],
    queryFn: async () => {
      const lines = (receipt?: string) => apiFetch<UninvoicedLines>(withQuery(`/branches/${branchId}/suppliers/${supplierId}/uninvoiced-receipt-lines`, { receiptId: receipt }));
      const [all, wanted, supplier] = await Promise.all([lines(), receiptId ? lines(receiptId) : undefined, opened?.data.supplier ?? apiFetch<Supplier>(`/suppliers/${supplierId}`)]);
      return { all, wanted, supplier };
    },
    enabled: supplierId !== '',
    gcTime: 0,
    refetchOnReconnect: false,
  });

  if (!supplierId) {
    return (
      <>
        <PageHeader title={t('new')} />
        <div className="max-w-xl">
          <Combobox label={t('supplier')} hint={t('supplierHint')} value={null} onChange={(choice) => choice && setStart({ supplierId: choice.id, receiptId: '' })} {...supplierChoices(format.language)} />
        </div>
      </>
    );
  }
  return (
    <QueryView query={data}>
      {({ all, wanted, supplier }) => {
        const first = [...(opened?.data.lines.map(sourceOf) ?? []), ...(wanted?.items ?? [])];
        const rows = [...new Map<string, SourceLine>([...first, ...all.items].map((l) => [l.id, l])).values()];
        return <InvoiceEditor branchId={branchId} record={opened} supplier={supplier} rows={rows} hasMore={all.totalCount > all.items.length} receiptId={receiptId} onOtherSupplier={() => setStart({ supplierId: '', receiptId: '' })} {...editor} />;
      }}
    </QueryView>
  );
}

