import { useTranslation } from 'react-i18next';
import { ApiError, hasCode } from '../../api/client';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { showExpiry } from './receipts';

/** Why a draft was not saved or posted, and what can be done. Nothing that was typed is lost by any of these. */
export function ReceiptProblem({ error, onOverwrite, onReload }: { error: unknown; onOverwrite: () => void; onReload: () => unknown }) {
  const { t } = useTranslation('receipts');
  if (error instanceof ApiError && error.status === 412) {
    return (
      <Alert tone="danger">
        <p>{t('conflict.text')}</p>
        <div className="mt-3 flex flex-wrap gap-3 text-ink">
          <Button variant="secondary" onClick={onOverwrite}>
            {t('conflict.overwrite')}
          </Button>
          <Button variant="secondary" onClick={() => void onReload()}>
            {t('conflict.reload')}
          </Button>
        </div>
      </Alert>
    );
  }
  const knownExpiry = hasCode(error, 'INVENTORY.BATCH_EXPIRY_MISMATCH') && (error.extensions.existingExpiryDate as string | undefined);
  return (
    <div className="space-y-3 empty:hidden">
      <ErrorAlert error={error} />
      {knownExpiry && (
        <p>
          {t('knownExpiry')} <bdi dir="ltr">{showExpiry(knownExpiry)}</bdi>
        </p>
      )}
      {(hasCode(error, 'PROCUREMENT.RECEIPT_NOT_DRAFT') || hasCode(error, 'PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION')) && (
        <Button variant="secondary" onClick={() => void onReload()}>
          {t('common:reload')}
        </Button>
      )}
    </div>
  );
}
