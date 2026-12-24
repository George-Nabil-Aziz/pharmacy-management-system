import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useCan } from '../../auth/session';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { REASON } from '../suppliers/suppliers';
import type { Receipt, ShortShelfLife } from './receipts';

interface Warning extends ShortShelfLife {
  name: string;
  batchNumber: string;
  /** What was already typed. */
  reason: string;
}

interface Props {
  warnings: Warning[];
  receipt: Receipt;
  busy: boolean;
  /** Gets the reason of every short-dated line, by its position. */
  onConfirm: (reasons: Map<number, string>) => void;
  onClose: () => void;
}

const schema = z.object({ reasons: z.array(z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code)) });

/** Confirms the posting. Stock below the minimum shelf life needs a reason and the permission to accept it (US-05-05). */
export function PostDialog({ warnings, receipt, busy, onConfirm, onClose }: Props) {
  const { t } = useTranslation('receipts');
  const format = useFormatSettings();
  const canOverride = useCan('procurement.receipts.override-shelf-life');
  const { field, onSubmit, form } = useApiForm(schema, { reasons: warnings.map((w) => w.reason) }, async ({ reasons }) => onConfirm(new Map(warnings.map((w, i) => [w.line, reasons[i]]))));
  const shortDated = (w: Warning) => (
    <>
      <bdi className="font-medium">{w.name}</bdi> <bdi dir="ltr">{w.batchNumber}</bdi>
      <span className="block text-sm text-muted">{t('post.remaining', { days: formatNumber(w.remainingDays, format), minimum: formatNumber(w.minimumDays, format) })}</span>
    </>
  );

  if (warnings.length > 0 && !canOverride) {
    return (
      <Dialog title={t('post.shortTitle')} onClose={onClose}>
        <div className="space-y-4">
          <Alert tone="warning">{t('post.notPermitted')}</Alert>
          <ul className="space-y-2">
            {warnings.map((w) => (
              <li key={w.line}>{shortDated(w)}</li>
            ))}
          </ul>
        </div>
        <DialogActions>
          <Button variant="secondary" onClick={onClose}>
            {t('common:close')}
          </Button>
        </DialogActions>
      </Dialog>
    );
  }
  return (
    <FormDialog title={t('post.title')} onSubmit={onSubmit} failure={null} busy={busy} onClose={onClose} submitLabel={t('post.confirm')} wide={warnings.length > 0}>
      <p>
        {t('post.summary', { supplier: localName(receipt.supplier, format.language), lines: formatNumber(receipt.lines.length, format), total: formatMoney(receipt.totalNetAmount, format) })}
      </p>
      <p className="text-muted">{t('post.help')}</p>
      {warnings.length > 0 && (
        <>
          <Alert tone="warning">{t('post.short')}</Alert>
          <ul className="space-y-4">
            {warnings.map((w, i) => (
              <li key={w.line}>
                <p className="mb-1">{shortDated(w)}</p>
                <TextField label={t('post.reasonOf', { name: w.name })} dir="auto" autoComplete="off" maxLength={REASON.max} {...field(`reasons.${i}`)} />
              </li>
            ))}
          </ul>
          {warnings.length > 1 && (
            <Button variant="quiet" onClick={() => form.setValue('reasons', warnings.map(() => form.getValues('reasons.0')))}>
              {t('post.sameReason')}
            </Button>
          )}
        </>
      )}
    </FormDialog>
  );
}
