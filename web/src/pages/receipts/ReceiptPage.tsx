import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { QueryView } from '../../ui/QueryView';
import { ReceiptEditor } from './ReceiptEditor';
import { receiptKey, receiptsPage, receiptsPath, type Receipt } from './receipts';
import { ReceiptView } from './ReceiptView';

/**
 * One goods receipt, or a new one at `…/receipts/new`: the editor for a draft, otherwise the finished document. The first
 * save gives a new receipt its own address without closing the editor.
 */
export function ReceiptPage() {
  const { t } = useTranslation('errors');
  const { branchId, receiptId } = useParams() as { branchId: string; receiptId: string };
  const navigate = useNavigate();
  const queries = useQueryClient();
  const canCreate = useCan('procurement.receipts.create');
  const location = useLocation();
  const isNew = receiptId === 'new';
  /** Names the open editor. It stays the same when a new receipt gets its own address. */
  const editorKey = (location.state as { editor?: string } | null)?.editor ?? (isNew ? location.key : receiptId);
  const { query, version, reload, saved } = useRecord<Receipt>(receiptKey(branchId, receiptId), isNew ? null : `${receiptsPath(branchId)}/${receiptId}`);
  const [posted, setPosted] = useState(false);

  const created = (record: Versioned<Receipt>) => {
    const { id } = record.data;
    queries.setQueryData(receiptKey(branchId, id), record);
    void navigate(`${receiptsPage(branchId)}/${id}`, { replace: true, state: { keepsForm: true, editor: editorKey } });
  };
  const finished = (record: Versioned<Receipt>) => {
    saved(record);
    setPosted(true);
  };
  const editor = (record?: Versioned<Receipt>) => (
    <ReceiptEditor key={`${editorKey}-${version}`} branchId={branchId} record={record} onCreated={created} onPosted={finished} onReload={reload} />
  );

  if (isNew) return canCreate ? editor() : <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { keySeparator: false })}</Alert>;
  if (query.data?.data.status === 'Draft' && canCreate) return editor(query.data);
  return <QueryView query={query}>{(record) => <ReceiptView branchId={branchId} receipt={record.data} posted={posted} onSaved={saved} />}</QueryView>;
}
