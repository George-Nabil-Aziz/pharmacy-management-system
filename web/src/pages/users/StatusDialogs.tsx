import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { SelectField, TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';

const reason = z.string().trim().min(3, 'IDENTITY.REASON_REQUIRED').max(500, 'IDENTITY.REASON_REQUIRED');

export function DeactivateDialog({ userId, onDone, onClose }: { userId: string; onDone: () => void; onClose: () => void }) {
  const { t } = useTranslation('users');
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(z.object({ reason }), { reason: '' }, async (body) => {
    await apiFetch(`/users/${userId}/deactivate`, { method: 'POST', body });
    onDone();
  });
  return (
    <FormDialog title={t('deactivate')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('deactivate')} danger>
      <p>{t('deactivateHelp')}</p>
      <TextAreaField label={t('reason')} maxLength={500} error={errorOf('reason')} {...register('reason')} />
    </FormDialog>
  );
}

const modes = z.object({ mode: z.enum(['email', 'temporaryPassword']) });

/** `onDone` gets the temporary password, or nothing when a link was e-mailed. */
export function ResetPasswordDialog({ userId, onDone, onClose }: { userId: string; onDone: (password?: string) => void; onClose: () => void }) {
  const { t } = useTranslation('users');
  const { register, onSubmit, failure, busy, form } = useApiForm(modes, { mode: 'email' }, async (body) => {
    const result = await apiFetch<{ temporaryPassword?: string }>(`/users/${userId}/password-reset`, { method: 'POST', body });
    onDone(result.temporaryPassword);
  });
  const mode = useWatch({ control: form.control, name: 'mode' });
  return (
    <FormDialog title={t('resetPassword')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('resetPassword')}>
      <p>{t('resetHelp')}</p>
      <SelectField label={t('resetMode')} hint={t(`resetHints.${mode}`)} {...register('mode')}>
        <option value="email">{t('resetModes.email')}</option>
        <option value="temporaryPassword">{t('resetModes.temporaryPassword')}</option>
      </SelectField>
    </FormDialog>
  );
}
