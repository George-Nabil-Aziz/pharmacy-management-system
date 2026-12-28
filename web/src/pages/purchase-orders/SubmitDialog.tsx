import { useTranslation } from 'react-i18next';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Dialog, DialogActions } from '../../ui/Dialog';
import type { Credit, Order } from './orders';

interface Props {
  order: Order;
  /** Set when the server asked to confirm that the credit limit is exceeded. */
  exceeded: { credit?: Credit } | null;
  busy: boolean;
  onConfirm: () => void;
  onClose: () => void;
}

/** Asks before the order leaves the hands of its writer, and once more when it exceeds the credit limit (US-05-10). */
export function SubmitDialog({ order, exceeded, busy, onConfirm, onClose }: Props) {
  const { t } = useTranslation('purchaseOrders');
  const format = useFormatSettings();
  const credit = exceeded?.credit;
  return (
    <Dialog title={t('submit.title')} onClose={onClose}>
      <div className="space-y-4">
        <p>{t('submit.summary', { supplier: localName(order.supplier, format.language), lines: formatNumber(order.lines.length, format), total: formatMoney(order.totalAmount, format) })}</p>
        <p className="text-muted">{t('submit.help')}</p>
        {exceeded && <Alert tone="warning">{t('submit.exceeded')}</Alert>}
        {credit && (
          <dl className="space-y-1">
            {(['balance', 'openOrders', 'order', 'projected', 'limit'] as const).map((name) => (
              <div key={name} className="flex justify-between gap-4">
                <dt>{t(`credit.${name}`)}</dt>
                <dd className="tabular-nums">
                  <bdi>{formatMoney(credit[name], format)}</bdi>
                </dd>
              </div>
            ))}
          </dl>
        )}
      </div>
      <DialogActions>
        <Button variant="secondary" onClick={onClose}>
          {t('common:cancel')}
        </Button>
        <Button busy={busy} onClick={onConfirm}>
          {t(exceeded ? 'submit.anyway' : 'submit.confirm')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
