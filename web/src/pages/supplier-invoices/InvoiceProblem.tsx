import { useTranslation } from 'react-i18next';
import { ApiError, hasCode } from '../../api/client';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';

interface Props {
  error: unknown;
  /** The list with the invoice that has the same number. */
  sameNumber: string;
  onOverwrite: () => void;
  onReload: () => unknown;
}

/** Why a draft was not saved or posted, and what can be done. Nothing that was typed is lost by any of these. */
export function InvoiceProblem({ error, sameNumber, onOverwrite, onReload }: Props) {
  const { t } = useTranslation('supplierInvoices');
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
  return (
    <div className="space-y-3 empty:hidden">
      <ErrorAlert error={error} />
      {/* Also the way on after an answer was lost: the first attempt may have been saved. */}
      {hasCode(error, 'PROCUREMENT.SUPPLIER_INVOICE_NUMBER_DUPLICATE') && (
        <ButtonLink to={sameNumber} variant="secondary">
          {t('showSameNumber')}
        </ButtonLink>
      )}
      {hasCode(error, 'PROCUREMENT.INVOICE_NOT_DRAFT') && (
        <Button variant="secondary" onClick={() => void onReload()}>
          {t('common:reload')}
        </Button>
      )}
    </div>
  );
}
