import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { requiredText } from '../../lib/fields';
import { formatNumber, toWesternDigits } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Approval } from '../../stores/cart';
import { TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import type { Quote } from './pos';

const schema = z.object({ email: requiredText, password: z.string().min(1, 'COMMON.REQUIRED'), code: z.string().transform(toWesternDigits), reason: requiredText });

interface Props {
  branchId: string;
  required: NonNullable<Quote['requiredOverride']>;
  reason: string;
  notice: ReactNode;
  onApproved: (approval: Approval, reason: string) => void;
  onClose: () => void;
}

/** A manager approves the discount with their own sign-in data (US-06-07). Nothing they type is kept, and the cashier stays signed in. */
export function ApprovalDialog({ branchId, required, reason, notice, onApproved, onClose }: Props) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const form = useApiForm(
    schema,
    { email: '', password: '', code: '', reason },
    async (v) => {
      const granted = await apiFetch<{ managerOverrideId: string; expiresAt: string; overridingUser: { fullName: string } }>(`/branches/${branchId}/auth/override`, {
        method: 'POST',
        body: { overriderEmail: v.email, password: v.password, code: v.code.trim() || undefined, reason: v.reason, permission: required.permission, contextType: required.contextType, contextHash: required.contextHash },
      });
      onApproved({ overrideId: granted.managerOverrideId, percent: required.approvedDiscountPercent, expiresAt: granted.expiresAt, by: granted.overridingUser.fullName }, v.reason);
      onClose();
    },
    { overriderEmail: 'email' },
  );
  return (
    <FormDialog title={t('approval.title')} onSubmit={form.onSubmit} failure={form.failure} busy={form.busy} onClose={onClose} submitLabel={t('approval.approve')}>
      {notice}
      <p>{t('approval.help', { percent: formatNumber(required.approvedDiscountPercent, format) })}</p>
      <TextField label={t('approval.email')} type="email" dir="ltr" autoComplete="off" data-autofocus {...form.field('email')} />
      <TextField label={t('approval.password')} type="password" dir="ltr" autoComplete="new-password" {...form.field('password')} />
      <TextField label={t('common:approval.code')} hint={t('common:approval.codeHint')} dir="ltr" autoComplete="off" {...form.field('code')} />
      <TextField label={t('discountReason')} dir="auto" autoComplete="off" maxLength={200} {...form.field('reason')} />
    </FormDialog>
  );
}
