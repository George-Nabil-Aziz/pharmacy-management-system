import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../api/client';
import { requiredText } from '../lib/fields';
import { toWesternDigits } from '../lib/format';
import { useApiForm } from '../lib/useApiForm';
import { TextField } from './Field';
import { FormDialog } from './FormDialog';

/** What an answer asks for when somebody else has to approve (`requiredOverride`). */
export interface RequiredOverride {
  permission: string;
  contextType: string;
  contextHash: string;
}

export interface GrantedOverride {
  overrideId: string;
  expiresAt: string;
  by: string;
}

const schema = z.object({ email: requiredText, password: z.string().min(1, 'COMMON.REQUIRED'), code: z.string().transform(toWesternDigits) });

interface Props {
  branchId: string;
  title: string;
  required: RequiredOverride;
  onApproved: (granted: GrantedOverride) => unknown;
  onClose: () => void;
  /** What is approved. */
  children: ReactNode;
}

/** Somebody with the permission approves with their own sign-in data (US-01-17). Nothing they type is kept, and the user stays signed in. */
export function OverrideDialog({ branchId, title, required, onApproved, onClose, children }: Props) {
  const { t } = useTranslation();
  const form = useApiForm(
    schema,
    { email: '', password: '', code: '' },
    async (v) => {
      const granted = await apiFetch<{ managerOverrideId: string; expiresAt: string; overridingUser: { fullName: string } }>(`/branches/${branchId}/auth/override`, {
        method: 'POST',
        body: { overriderEmail: v.email, password: v.password, code: v.code.trim() || undefined, permission: required.permission, contextType: required.contextType, contextHash: required.contextHash },
      });
      await onApproved({ overrideId: granted.managerOverrideId, expiresAt: granted.expiresAt, by: granted.overridingUser.fullName });
    },
    { overriderEmail: 'email' },
  );
  return (
    <FormDialog title={title} onSubmit={form.onSubmit} failure={form.failure} busy={form.busy} onClose={onClose} submitLabel={t('approval.approve')}>
      {children}
      <TextField label={t('approval.email')} type="email" dir="ltr" autoComplete="off" data-autofocus {...form.field('email')} />
      <TextField label={t('approval.password')} type="password" dir="ltr" autoComplete="new-password" {...form.field('password')} />
      <TextField label={t('approval.code')} hint={t('approval.codeHint')} dir="ltr" autoComplete="off" {...form.field('code')} />
    </FormDialog>
  );
}
