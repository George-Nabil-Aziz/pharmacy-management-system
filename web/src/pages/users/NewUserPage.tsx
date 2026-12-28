import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useSession } from '../../auth/session';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { usePreferences } from '../../stores/preferences';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { CheckboxField, CheckboxGroup, SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { email } from '../auth/rules';
import { BranchFields } from './BranchFields';
import { TemporaryPassword } from './TemporaryPassword';
import { branchFields, OWNER, profileFields, roleIds, toAssignments, useGrantableRoles, USERS, type Role } from './users';

const schema = z.object({ method: z.enum(['invitation', 'temporaryPassword']), email, ...profileFields, roleIds, allBranches: z.boolean(), ...branchFields });

/** Adds a user: by an e-mailed invitation, or with a temporary password that the manager hands over. */
export function NewUserPage() {
  const { t } = useTranslation('users');
  const navigate = useNavigate();
  const roles = useGrantableRoles();
  const [created, setCreated] = useState<{ id: string; password: string } | null>(null);
  return (
    <>
      <PageHeader title={t('new.title')} />
      {created ? (
        <TemporaryPassword password={created.password} onDone={() => void navigate(`/settings/users/${created.id}`)} />
      ) : (
        <QueryView query={roles}>{(list) => <NewUserForm roles={list} onPassword={(id, password) => setCreated({ id, password })} />}</QueryView>
      )}
    </>
  );
}

function NewUserForm({ roles, onPassword }: { roles: Role[]; onPassword: (id: string, password: string) => void }) {
  const { t } = useTranslation('users');
  const language = usePreferences((s) => s.language);
  const navigate = useNavigate();
  const queries = useQueryClient();
  const me = useSession((s) => s.me!);
  const onlyBranch = me.branches.length === 1 ? [me.branches[0].id] : [];

  const unsaved = useRef(false);
  const { register, onSubmit, errorOf, failure, busy, form } = useApiForm(
    schema,
    { method: 'invitation', email: '', fullName: '', phoneNumber: '', preferredLanguage: 'ar', roleIds: [], allBranches: false, branchIds: onlyBranch, defaultBranchId: '' },
    async ({ method, branchIds, defaultBranchId, ...user }) => {
      const body = { ...user, branches: toAssignments({ branchIds, defaultBranchId }) };
      if (method === 'temporaryPassword') {
        const user = await apiFetch<{ id: string; temporaryPassword: string }>('/users', { method: 'POST', body });
        onPassword(user.id, user.temporaryPassword);
      } else {
        const { userId } = await apiFetch<{ userId: string }>('/users/invitations', { method: 'POST', body });
        unsaved.current = false;
        await navigate(`/settings/users/${userId}`, { state: { message: 'invited' } });
      }
      void queries.invalidateQueries({ queryKey: USERS });
    },
    { branches: 'branchIds' },
  );
  const { isDirty } = form.formState;
  useEffect(() => {
    unsaved.current = isDirty;
  }, [isDirty]);
  const [method, chosenRoles, allBranches, branchIds] = useWatch({ control: form.control, name: ['method', 'roleIds', 'allBranches', 'branchIds'] });
  const owner = roles.some((r) => r.systemCode === OWNER && chosenRoles.includes(r.id));

  return (
    <form onSubmit={onSubmit} noValidate className="max-w-2xl space-y-4">
      <UnsavedWarning unsaved={unsaved} />
      <ErrorAlert error={failure} />
      <SelectField label={t('new.method')} hint={t(`new.hints.${method}`)} {...register('method')}>
        <option value="invitation">{t('new.invitation')}</option>
        <option value="temporaryPassword">{t('new.temporaryPassword')}</option>
      </SelectField>
      <TextField label={t('fullName')} autoComplete="off" error={errorOf('fullName')} {...register('fullName')} />
      <TextField label={t('email')} type="email" dir="ltr" autoComplete="off" error={errorOf('email')} {...register('email')} />
      <TextField label={t('phone')} hint={t('phoneHint')} type="tel" dir="ltr" autoComplete="off" error={errorOf('phoneNumber')} {...register('phoneNumber')} />
      <SelectField label={t('preferredLanguage')} hint={t('preferredLanguageHint')} error={errorOf('preferredLanguage')} {...register('preferredLanguage')}>
        <option value="ar">{t('languages.ar')}</option>
        <option value="en">{t('languages.en')}</option>
      </SelectField>
      <CheckboxGroup label={t('roles')} error={errorOf('roleIds')} options={roles.map((r) => ({ value: r.id, label: localName(r, language) }))} {...register('roleIds')} />
      {me.roles.includes(OWNER) && !owner && <CheckboxField label={t('allBranches')} {...register('allBranches')} />}
      {owner ? (
        <p className="text-muted">{t('ownerScope')}</p>
      ) : (
        !allBranches && <BranchFields branchIds={register('branchIds')} defaultBranchId={register('defaultBranchId')} chosen={branchIds} error={errorOf('branchIds')} />
      )}
      <div className="flex flex-wrap gap-3">
        <Button type="submit" busy={busy}>
          {t(`new.submit.${method}`)}
        </Button>
        <ButtonLink to="/settings/users" variant="secondary">
          {t('common:cancel')}
        </ButtonLink>
      </div>
    </form>
  );
}
