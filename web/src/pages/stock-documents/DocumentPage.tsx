import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Loading, QueryView } from '../../ui/QueryView';
import { DocumentEditor } from './DocumentEditor';
import { documentsKey, documentsPage, documentsPath, KINDS, useOpeningLock, type Kind, type StockDocument } from './documents';
import { DocumentView } from './DocumentView';
import type { ImportSummary } from './ImportPage';
import { ClosedNotice } from './OpeningLockSection';

/**
 * One stock document, or a new one at `…/new`: the editor for a draft, otherwise the finished document. The first save gives a
 * new document its own address without closing the editor.
 */
export function DocumentPage({ kind }: { kind: Kind }) {
  const { t } = useTranslation(['stockDocuments', 'errors']);
  const { branchId, documentId } = useParams() as { branchId: string; documentId: string };
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const canCreate = useCan(KINDS[kind].create);
  const location = useLocation();
  const state = location.state as { editor?: string; message?: string; summary?: ImportSummary } | null;
  const isNew = documentId === 'new';
  /** Names the open editor. It stays the same when a new document gets its own address. */
  const editorKey = state?.editor ?? (isNew ? location.key : documentId);
  const key = (id: string) => [...documentsKey(branchId, kind), 'detail', id];
  const { query, version, reload } = useRecord<StockDocument>(key(documentId), isNew ? null : `${documentsPath(branchId, kind)}/${documentId}`);
  const lock = useOpeningLock(branchId, kind === 'openingBalances');
  const [message, setMessage] = useState(state?.message);

  const created = (record: Versioned<StockDocument>) => {
    queries.setQueryData(key(record.data.id), record);
    void navigate(`${documentsPage(branchId, kind)}/${record.data.id}`, { replace: true, state: { keepsForm: true, editor: editorKey } });
  };
  const changed = async (now?: string) => {
    await reload();
    setMessage(now);
  };
  const editor = (record?: Versioned<StockDocument>) => (
    <DocumentEditor
      key={`${editorKey}-${version}`}
      kind={kind}
      branchId={branchId}
      record={record}
      onCreated={created}
      onSubmitted={() => changed('submitted')}
      onReload={async () => {
        await lock.refetch(); // the opening balances may have been closed meanwhile
        await changed();
      }}
    />
  );

  if (isNew && !canCreate) return <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { ns: 'errors', keySeparator: false })}</Alert>;
  if (lock.isLoading) return <Loading />;
  if (isNew && lock.data?.locked) return <ClosedNotice lock={lock.data} />;
  const document = query.data?.data;
  const isEdited = document?.status === 'Draft' && canCreate && !lock.data?.locked;
  /** What was just done; a submitted document says itself whether it was posted. */
  const note = message === 'submitted' ? document && document.status !== 'Draft' && document.status : message;
  return (
    <>
      <div className="mb-4 space-y-3 empty:hidden">
        {note && note !== 'PendingApproval' && <Alert>{t(`messages.${note}`, { rows: formatNumber(state?.summary?.rowsRead ?? 0, format), lines: formatNumber(state?.summary?.linesCreated ?? 0, format), merged: formatNumber(state?.summary?.merged ?? 0, format) })}</Alert>}
        {document?.status === 'Draft' && lock.data?.locked && <ClosedNotice lock={lock.data} />}
      </div>
      {/* The first save must not move the editor to another place of the page, which would close it. */}
      {isNew || isEdited ? editor(query.data) : <QueryView query={query}>{(record) => <DocumentView kind={kind} branchId={branchId} record={record} onChanged={changed} />}</QueryView>}
    </>
  );
}
