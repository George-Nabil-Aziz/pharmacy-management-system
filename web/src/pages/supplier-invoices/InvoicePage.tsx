import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { QueryView } from '../../ui/QueryView';
import { InvoiceDraft } from './InvoiceDraft';
import { invoiceKey, invoicesPage, invoicesPath, type Invoice } from './invoices';
import { InvoiceView } from './InvoiceView';

/**
 * One supplier invoice, or a new one at `…/supplier-invoices/new`: the editor for a draft, otherwise the finished document.
 * The first save gives a new invoice its own address without closing the editor.
 */
export function InvoicePage() {
  const { t } = useTranslation('errors');
  const { branchId, invoiceId } = useParams() as { branchId: string; invoiceId: string };
  const navigate = useNavigate();
  const queries = useQueryClient();
  const canManage = useCan('procurement.supplier-invoices.manage');
  const location = useLocation();
  const isNew = invoiceId === 'new';
  /** Names the open editor. It stays the same when a new invoice gets its own address. */
  const editorKey = (location.state as { editor?: string } | null)?.editor ?? (isNew ? location.key : invoiceId);
  const { query, version, reload, saved } = useRecord<Invoice>(invoiceKey(branchId, invoiceId), isNew ? null : `${invoicesPath(branchId)}/${invoiceId}`);
  const [message, setMessage] = useState<'posted' | 'cancelled' | null>(null);

  const created = (record: Versioned<Invoice>) => {
    const { id } = record.data;
    queries.setQueryData(invoiceKey(branchId, id), record);
    void navigate(`${invoicesPage(branchId)}/${id}`, { replace: true, state: { keepsForm: true, editor: editorKey } });
  };
  const finished = (record: Versioned<Invoice>) => {
    saved(record);
    setMessage(record.data.status === 'Cancelled' ? 'cancelled' : 'posted');
  };
  const draft = (record?: Versioned<Invoice>) => (
    <InvoiceDraft key={`${editorKey}-${version}`} branchId={branchId} record={record} onCreated={created} onFinished={finished} onReload={reload} />
  );

  if (isNew) return canManage ? draft() : <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { keySeparator: false })}</Alert>;
  if (query.data?.data.status === 'Draft' && canManage) return draft(query.data);
  return <QueryView query={query}>{(record) => <InvoiceView branchId={branchId} invoice={record.data} message={message} onFinished={finished} onReload={reload} />}</QueryView>;
}
