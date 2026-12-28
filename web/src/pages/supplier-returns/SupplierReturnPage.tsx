import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { QueryView } from '../../ui/QueryView';
import { SupplierReturnEditor } from './SupplierReturnEditor';
import { returnsKey, returnsPage, returnsPath, type SupplierReturn } from './supplierReturns';
import { SupplierReturnView } from './SupplierReturnView';

/**
 * One return to a supplier, or a new one at `…/supplier-returns/new`: the editor for a draft, otherwise the finished document.
 * The first save gives a new return its own address without closing the editor.
 */
export function SupplierReturnPage() {
  const { t } = useTranslation('errors');
  const { branchId, returnId } = useParams() as { branchId: string; returnId: string };
  const navigate = useNavigate();
  const queries = useQueryClient();
  const canCreate = useCan('procurement.supplier-returns.create');
  const location = useLocation();
  const isNew = returnId === 'new';
  /** Names the open editor. It stays the same when a new return gets its own address. */
  const editorKey = (location.state as { editor?: string } | null)?.editor ?? (isNew ? location.key : returnId);
  const key = (id: string) => [...returnsKey(branchId), 'detail', id];
  const { query, version, reload, saved } = useRecord<SupplierReturn>(key(returnId), isNew ? null : `${returnsPath(branchId)}/${returnId}`);
  const [posted, setPosted] = useState(false);

  const created = (record: Versioned<SupplierReturn>) => {
    queries.setQueryData(key(record.data.id), record);
    void navigate(`${returnsPage(branchId)}/${record.data.id}`, { replace: true, state: { keepsForm: true, editor: editorKey } });
  };
  const finished = (record: Versioned<SupplierReturn>) => {
    saved(record);
    setPosted(true);
    // The stock and what is owed to the supplier are different now.
    void queries.invalidateQueries({ queryKey: [['branch', branchId], 'stock'] });
  };
  const editor = (record?: Versioned<SupplierReturn>) => (
    <SupplierReturnEditor key={`${editorKey}-${version}`} branchId={branchId} record={record} onCreated={created} onPosted={finished} onReload={reload} />
  );

  if (isNew) return canCreate ? editor() : <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { keySeparator: false })}</Alert>;
  if (query.data?.data.status === 'Draft' && canCreate) return editor(query.data);
  return <QueryView query={query}>{(record) => <SupplierReturnView branchId={branchId} record={record} posted={posted} onPosted={finished} onReload={reload} />}</QueryView>;
}
