import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetchWithEtag } from '../../api/client';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import type { Versioned } from '../../lib/useRecord';
import { usePreferences } from '../../stores/preferences';
import { CheckboxGroup, SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { BranchFields } from './BranchFields';
import { branchFields, profileFields, roleIds, toAssignments, type Role, type User } from './users';

interface Props {
  user: Versioned<User>;
  onSaved: (user: Versioned<User>) => void;
  onReload: () => unknown;
  onClose: () => void;
}

const save = ({ data, etag }: Versioned<User>, method: 'PATCH' | 'PUT', part: string, body: unknown) =>
  apiFetchWithEtag<User>(`/users/${data.id}${part}`, { method, body, ifMatch: etag ?? undefined });

export function ProfileDialog({ user, onSaved, onReload, onClose }: Props) {
  const { t } = useTranslation('users');
  const { fullName, phoneNumber, preferredLanguage } = user.data;
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(z.object(profileFields), { fullName, phoneNumber: phoneNumber ?? '', preferredLanguage }, async (values) =>
    onSaved(await save(user, 'PATCH', '', values)),
  );
  return (
    <FormDialog title={t('editProfile')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <TextField label={t('fullName')} error={errorOf('fullName')} {...register('fullName')} />
      <TextField label={t('phone')} hint={t('phoneHint')} type="tel" dir="ltr" error={errorOf('phoneNumber')} {...register('phoneNumber')} />
      <SelectField label={t('preferredLanguage')} hint={t('preferredLanguageHint')} error={errorOf('preferredLanguage')} {...register('preferredLanguage')}>
        <option value="ar">{t('languages.ar')}</option>
        <option value="en">{t('languages.en')}</option>
      </SelectField>
    </FormDialog>
  );
}

export function RolesDialog({ user, roles, onSaved, onReload, onClose }: Props & { roles: Role[] }) {
  const { t } = useTranslation('users');
  const language = usePreferences((s) => s.language);
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(z.object({ roleIds }), { roleIds: user.data.roles.map((r) => r.id) }, async (values) =>
    onSaved(await save(user, 'PUT', '/roles', values)),
  );
  return (
    <FormDialog title={t('changeRoles')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <CheckboxGroup label={t('roles')} error={errorOf('roleIds')} options={roles.map((r) => ({ value: r.id, label: localName(r, language) }))} {...register('roleIds')} />
    </FormDialog>
  );
}

export function BranchesDialog({ user, onSaved, onReload, onClose }: Props) {
  const { t } = useTranslation('users');
  const assigned = user.data.branches;
  const { register, onSubmit, errorOf, failure, busy, form } = useApiForm(
    z.object(branchFields),
    { branchIds: assigned.map((b) => b.branchId), defaultBranchId: assigned.find((b) => b.isDefault)?.branchId ?? '' },
    async (values) => onSaved(await save(user, 'PUT', '/branches', { branches: toAssignments(values) })),
    { branches: 'branchIds' },
  );
  const chosen = useWatch({ control: form.control, name: 'branchIds' });
  return (
    <FormDialog title={t('changeBranches')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <BranchFields branchIds={register('branchIds')} defaultBranchId={register('defaultBranchId')} chosen={chosen} error={errorOf('branchIds')} />
    </FormDialog>
  );
}
