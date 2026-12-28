import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { decimalText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import type { useUnconfirmed } from '../pos/useUnconfirmed';
import { REASON_CATEGORIES } from './cash';

const NOTE = 'SALES.NOTE_INVALID';
const AMOUNT = 'SALES.AMOUNT_INVALID';
const schema = z.object({
  type: z.enum(['CashIn', 'CashOut']),
  amount: decimalText(2, AMOUNT).refine((v) => v !== '', 'COMMON.REQUIRED').refine((v) => v === '' || (Number(v) > 0 && Number(v) <= 100_000), AMOUNT),
  reasonCategory: z.enum(REASON_CATEGORIES),
  note: z.string().trim().min(5, NOTE).max(250, NOTE),
});

interface Props {
  path: string;
  /** A movement that was sent, but whose answer never came: it may only be sent again unchanged, or the cash could be recorded twice. */
  unconfirmed: ReturnType<typeof useUnconfirmed>;
  onSaved: () => void;
  onClose: () => void;
}

/** Cash added to or taken from a drawer outside a sale (US-06-09). */
export function CashMovementDialog({ path, unconfirmed, onSaved, onClose }: Props) {
  const { t } = useTranslation('cash');
  const [givingUp, setGivingUp] = useState(false);
  const { waiting, expired } = unconfirmed;
  const { form, field, onSubmit, failure, busy } = useApiForm(schema, { type: 'CashIn', amount: '', reasonCategory: 'FloatTopUp', note: '' }, async (body) => {
    if (await unconfirmed.send(path, body)) onSaved();
  });
  // Shows what is sent again, also when it is not what was typed here.
  useEffect(() => {
    if (waiting) form.reset(waiting.body as z.infer<typeof schema>);
  }, [form, waiting]);
  if (waiting && (expired || givingUp)) {
    return (
      <ConfirmDialog
        title={t('moveGiveUp')}
        confirmLabel={t('moveGiveUp')}
        danger
        onClose={expired ? onClose : () => setGivingUp(false)}
        onConfirm={async () => {
          unconfirmed.giveUp();
          onClose();
        }}
      >
        {expired && <p>{t('moveExpired')}</p>}
        <p>{t('moveGiveUpHelp')}</p>
      </ConfirmDialog>
    );
  }
  return (
    <FormDialog title={t('move')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      {waiting && (
        <Alert tone="warning">
          <p>{t('moveUnknown')}</p>
          <Button variant="secondary" className="mt-3 text-ink" disabled={busy} onClick={() => setGivingUp(true)}>
            {t('moveGiveUp')}
          </Button>
        </Alert>
      )}
      <fieldset disabled={waiting !== null} className="space-y-4">
        <SelectField label={t('moveType')} {...field('type')}>
          <option value="CashIn">{t('cashIn')}</option>
          <option value="CashOut">{t('cashOut')}</option>
        </SelectField>
        <TextField label={t('amount')} dir="ltr" inputMode="decimal" {...field('amount')} />
        <SelectField label={t('reasonCategory')} {...field('reasonCategory')}>
          {REASON_CATEGORIES.map((c) => (
            <option key={c} value={c}>
              {t(`reasonCategories.${c}`)}
            </option>
          ))}
        </SelectField>
        <TextAreaField label={t('note')} maxLength={250} {...field('note')} />
      </fieldset>
    </FormDialog>
  );
}
