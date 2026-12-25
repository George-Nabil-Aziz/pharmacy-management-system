import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { formatDateTime } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { QueryView } from '../../ui/QueryView';
import { useUserNames } from '../users/users';
import { documentsPath, useOpeningLock, type OpeningLock } from './documents';

/** Whether opening balances can still be entered, and closing them for good (US-04-09-AC4). */
export function OpeningLockSection({ branchId }: { branchId: string }) {
  const { t } = useTranslation('stockDocuments');
  const queries = useQueryClient();
  const lock = useOpeningLock(branchId);
  const [closing, setClosing] = useState(false);
  return (
    <div className="mb-6">
      <QueryView query={lock}>
        {(state) =>
          state.locked ? (
            <ClosedNotice lock={state} />
          ) : (
            <div className="flex flex-wrap items-center justify-between gap-3 rounded-md border border-line bg-surface p-4">
              <p className="max-w-2xl">{t('lock.open')}</p>
              <Button variant="danger" onClick={() => setClosing(true)}>
                {t('lock.close')}
              </Button>
            </div>
          )
        }
      </QueryView>
      {closing && (
        <ConfirmDialog
          title={t('lock.close')}
          confirmLabel={t('lock.confirm')}
          danger
          onClose={() => setClosing(false)}
          onConfirm={async () => queries.setQueryData(lock.key, await apiFetch<OpeningLock>(`${documentsPath(branchId, 'openingBalances')}/lock`, { method: 'POST' }))}
        >
          <Alert tone="warning">{t('lock.forGood')}</Alert>
          <p>{t('lock.help')}</p>
        </ConfirmDialog>
      )}
    </div>
  );
}

export function ClosedNotice({ lock }: { lock: OpeningLock }) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const userName = useUserNames();
  return (
    <Alert>
      {t('lock.closed')} {lock.lockedAt && <bdi>{formatDateTime(lock.lockedAt, format)}</bdi>} {lock.lockedBy && userName && <bdi>({userName(lock.lockedBy)})</bdi>}
    </Alert>
  );
}
