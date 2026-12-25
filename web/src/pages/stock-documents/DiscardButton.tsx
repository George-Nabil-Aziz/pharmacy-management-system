import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { apiFetch } from '../../api/client';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { documentsKey, documentsPage, documentsPath, type Kind } from './documents';

interface Props {
  kind: Kind;
  branchId: string;
  id: string;
  /** The version the user has in front of them, when they confirm. */
  etag: () => string | undefined;
  onReload: () => unknown;
  /** Runs before the page is left. */
  onDiscarded?: () => void;
}

/** Deletes a draft, so that the same stock cannot be posted from it later (BR-04-033). */
export function DiscardButton({ kind, branchId, id, etag, onReload, onDiscarded }: Props) {
  const { t } = useTranslation('stockDocuments');
  const navigate = useNavigate();
  const queries = useQueryClient();
  const [asking, setAsking] = useState(false);
  const close = () => setAsking(false);
  return (
    <>
      <Button variant="danger" onClick={() => setAsking(true)}>
        {t('discard.open')}
      </Button>
      {asking && (
        <ConfirmDialog
          title={t('discard.open')}
          confirmLabel={t('common:delete')}
          danger
          onClose={close}
          onReload={async () => {
            await onReload();
            close();
          }}
          onConfirm={async () => {
            await apiFetch(`${documentsPath(branchId, kind)}/${id}`, { method: 'DELETE', ifMatch: etag() });
            onDiscarded?.();
            queries.removeQueries({ queryKey: [...documentsKey(branchId, kind), 'list'] });
            await navigate(documentsPage(branchId, kind), { state: { message: 'discarded' } });
          }}
        >
          <p>{t('discard.help')}</p>
        </ConfirmDialog>
      )}
    </>
  );
}
