import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useCan } from '../../auth/session';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { REASON } from '../suppliers/suppliers';
import type { Invoice, InvoiceMatch } from './invoices';
import { Variance } from './Variance';

interface Props {
  invoice: Invoice;
  match: InvoiceMatch;
  busy: boolean;
  /** Gets the reason, which is empty when nothing differs. */
  onConfirm: (reason: string) => void;
  onClose: () => void;
}

const reasonSchema = z.object({ reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code) });
const noReason = z.object({ reason: z.string() });

/** Confirms the posting. An invoice that differs too much from the receipt needs a reason and the permission to accept it (US-05-14). */
export function PostInvoiceDialog({ invoice, match, busy, onConfirm, onClose }: Props) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const canApprove = useCan('procurement.supplier-invoices.approve-variance');
  const { field, onSubmit } = useApiForm(match.hasVariance ? reasonSchema : noReason, { reason: '' }, async ({ reason }) => onConfirm(reason));

  if (match.hasVariance && !canApprove) {
    return (
      <Dialog title={t('post.differs')} onClose={onClose} wide>
        <div className="space-y-4">
          <Alert tone="warning">{t('post.notPermitted')}</Alert>
          <Differences invoice={invoice} match={match} />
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
    <FormDialog title={t('post.title')} onSubmit={onSubmit} failure={null} busy={busy} onClose={onClose} submitLabel={t('post.confirm')} wide={match.hasVariance}>
      <p>{t('post.summary', { supplier: localName(invoice.supplier, format.language), number: invoice.supplierInvoiceNumber, total: formatMoney(invoice.totalAmount, format) })}</p>
      <p className="text-muted">{t('post.help')}</p>
      {match.hasVariance && (
        <>
          <Alert tone="warning">{t('post.needsReason')}</Alert>
          <Differences invoice={invoice} match={match} />
          <TextAreaField label={t('post.reason')} dir="auto" maxLength={REASON.max} {...field('reason')} />
        </>
      )}
    </FormDialog>
  );
}

function Differences({ invoice, match }: { invoice: Invoice; match: InvoiceMatch }) {
  const { t } = useTranslation('supplierInvoices');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const money = (value: number) => formatMoney(value, format, 4);
  return (
    <ul className="space-y-3">
      {match.lines
        .filter((l) => l.isFlagged)
        .map((l) => {
          const line = invoice.lines.find((i) => i.id === l.lineId)!;
          return (
            <li key={l.lineId}>
              <bdi className="font-medium">{names(line.medicine).primary}</bdi> <bdi dir="ltr">{line.batchNumber}</bdi> <Variance percent={l.priceVariancePercent} difference={l.difference} />
              <span className="block text-sm text-muted">
                {t('post.costs', { invoice: money(line.unitCostPerPack), receipt: money(l.receiptUnitCostPerPack) })}
                {line.discountPercent !== line.receiptDiscountPercent && ` ${t('post.discounts', { invoice: formatNumber(line.discountPercent, format), receipt: formatNumber(line.receiptDiscountPercent, format) })}`}
                {l.poUnitCostPerPack !== null && ` ${t('post.ordered', { order: money(l.poUnitCostPerPack) })}`}
              </span>
            </li>
          );
        })}
      {match.isTotalFlagged && <li>{t('post.total', { stated: formatMoney(invoice.supplierStatedTotal, format), total: formatMoney(invoice.totalAmount, format), difference: formatMoney(match.totalDifference, format) })}</li>}
      <li className="text-sm text-muted">{t('post.accepted', { percent: formatNumber(match.priceTolerancePercent, format), amount: formatMoney(match.totalToleranceAmount, format) })}</li>
    </ul>
  );
}
