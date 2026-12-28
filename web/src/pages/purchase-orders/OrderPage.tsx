import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { QueryView } from '../../ui/QueryView';
import { OrderEditor } from './OrderEditor';
import { orderKey, ordersPage, ordersPath, type Order } from './orders';
import { OrderView, type Step } from './OrderView';

/**
 * One purchase order, or a new one at `…/purchase-orders/new`: the editor for a draft, otherwise the document with its
 * next steps. The first save gives a new order its own address without closing the editor.
 */
export function OrderPage() {
  const { t } = useTranslation('errors');
  const { branchId, orderId } = useParams() as { branchId: string; orderId: string };
  const navigate = useNavigate();
  const queries = useQueryClient();
  const canCreate = useCan('procurement.purchase-orders.create');
  const location = useLocation();
  const isNew = orderId === 'new';
  /** Names the open editor. It stays the same when a new order gets its own address. */
  const editorKey = (location.state as { editor?: string } | null)?.editor ?? (isNew ? location.key : orderId);
  const { query, version, reload, saved } = useRecord<Order>(orderKey(branchId, orderId), isNew ? null : `${ordersPath(branchId)}/${orderId}`);
  /** What was just done on this page. */
  const [done, setDone] = useState<Step | null>(null);

  const created = (record: Versioned<Order>) => {
    queries.setQueryData(orderKey(branchId, record.data.id), record);
    void navigate(`${ordersPage(branchId)}/${record.data.id}`, { replace: true, state: { keepsForm: true, editor: editorKey } });
  };
  const changed = (step: Step) => (record: Versioned<Order>) => {
    saved(record);
    setDone(step);
  };
  const editor = (record?: Versioned<Order>) => (
    <OrderEditor key={`${editorKey}-${version}`} branchId={branchId} record={record} onCreated={created} onSubmitted={changed('submit')} onCancelled={changed('cancel')} onReload={reload} />
  );

  if (isNew) return canCreate ? editor() : <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { keySeparator: false })}</Alert>;
  if (query.data?.data.status === 'Draft' && canCreate) return editor(query.data);
  return <QueryView query={query}>{(record) => <OrderView branchId={branchId} record={record} done={done} onChanged={changed} onReload={reload} />}</QueryView>;
}
