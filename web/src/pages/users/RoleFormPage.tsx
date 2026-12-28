import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { z } from 'zod';
import { apiFetchWithEtag } from '../../api/client';
import { loadMe } from '../../auth/actions';
import { useSession } from '../../auth/session';
import { asText, decimalText } from '../../lib/fields';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { usePreferences } from '../../stores/preferences';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { CheckboxField, TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { useErrorText } from '../../ui/useErrorText';
import { ROLES, roleNames, usePermissionGroups, type PermissionGroup, type RoleDetail } from './users';

const schema = z.object({
  ...roleNames,
  description: z.string().trim().max(300, 'COMMON.TOO_LONG'),
  permissions: z.array(z.string()).min(1, 'IDENTITY.ROLE_PERMISSIONS_REQUIRED'),
  maxDiscountPercent: decimalText(2, 'IDENTITY.ROLE_DISCOUNT_INVALID').refine((v) => Number(v) <= 100, 'IDENTITY.ROLE_DISCOUNT_INVALID'),
});

export function NewRolePage() {
  const { t } = useTranslation('users');
  const catalog = usePermissionGroups();
  return (
    <>
      <PageHeader title={t('rolesPage.add')} />
      <QueryView query={catalog}>{(groups) => <RoleForm groups={groups} />}</QueryView>
    </>
  );
}

export function EditRolePage() {
  const { t } = useTranslation('users');
  const { roleId } = useParams() as { roleId: string };
  const catalog = usePermissionGroups();
  const { query, version, reload } = useRecord<RoleDetail>([...ROLES, roleId, 'edit'], `/roles/${roleId}`);
  return (
    <>
      <PageHeader title={t('rolesPage.edit')} description={t('rolesPage.editHelp')} />
      <QueryView query={catalog}>
        {(groups) => <QueryView query={query}>{(role) => <RoleForm key={`${roleId}-${version}`} groups={groups} role={role} onReload={reload} />}</QueryView>}
      </QueryView>
    </>
  );
}

/** Names, discount limit and permissions. What the user does not hold cannot be ticked: the server would refuse it (BR-01-009). */
function RoleForm({ groups, role, onReload }: { groups: PermissionGroup[]; role?: Versioned<RoleDetail>; onReload?: () => Promise<void> }) {
  const { t } = useTranslation('users');
  const errorText = useErrorText();
  const language = usePreferences((s) => s.language);
  const mine = useSession((s) => s.me!.permissions);
  const navigate = useNavigate();
  const queries = useQueryClient();
  const saved = role?.data;
  const unsaved = useRef(false);
  const { register, field, onSubmit, errorOf, failure, busy, form } = useApiForm(
    schema,
    { nameAr: saved?.nameAr ?? '', nameEn: saved?.nameEn ?? '', description: saved?.description ?? '', permissions: saved?.permissions ?? [], maxDiscountPercent: asText(saved?.maxDiscountPercent) },
    async (values) => {
      const body = { ...values, maxDiscountPercent: values.maxDiscountPercent || null };
      const { data } = await apiFetchWithEtag<RoleDetail>(saved ? `/roles/${saved.id}` : '/roles', { method: saved ? 'PUT' : 'POST', body, ifMatch: role?.etag ?? undefined });
      unsaved.current = false;
      void queries.invalidateQueries({ queryKey: ROLES });
      void loadMe().catch(() => undefined); // it may be the user's own role
      await navigate(`/settings/roles?role=${data.id}`, { state: { message: 'roleSaved' } });
    },
  );
  const { isDirty } = form.formState;
  useEffect(() => {
    unsaved.current = isDirty;
  }, [isDirty]);
  const chosen = useWatch({ control: form.control, name: 'permissions' });
  const error = errorOf('permissions');

  return (
    <form onSubmit={onSubmit} noValidate className="space-y-6">
      <UnsavedWarning unsaved={unsaved} />
      <ErrorAlert error={failure} onReload={onReload} />
      <div className="grid max-w-4xl items-start gap-4 sm:grid-cols-2">
        <TextField label={t('rolesPage.nameAr')} dir="rtl" autoComplete="off" {...field('nameAr')} />
        <TextField label={t('rolesPage.nameEn')} dir="ltr" autoComplete="off" {...field('nameEn')} />
        <TextAreaField label={t('rolesPage.description')} dir="auto" {...field('description')} />
        <TextField label={t('rolesPage.discount')} hint={t('rolesPage.discountHint')} inputMode="decimal" dir="ltr" autoComplete="off" {...field('maxDiscountPercent')} />
      </div>
      {error && (
        <p role="alert" className="text-danger">
          {errorText(error)}
        </p>
      )}
      {groups.map((g) => (
        <fieldset key={g.module} className="rounded-md border border-line bg-surface p-4">
          <legend className="px-2 text-lg font-semibold">{t(`modules.${g.module}`)}</legend>
          <div className="grid gap-x-8 gap-y-3 sm:grid-cols-2 lg:grid-cols-3">
            {g.permissions.map((p) => {
              const beyond = !mine.includes(p.code) && !chosen.includes(p.code);
              return (
                <div key={p.code}>
                  <CheckboxField label={localName(p, language)} value={p.code} disabled={beyond} aria-describedby={`${p.code}-help`} {...register('permissions')} />
                  <p id={`${p.code}-help`} className="ms-6 text-sm text-muted">
                    {language === 'ar' ? p.descriptionAr : p.descriptionEn}
                    {beyond && <span className="block">{t('rolesPage.notYours')}</span>}
                  </p>
                </div>
              );
            })}
          </div>
        </fieldset>
      ))}
      <div className="flex flex-wrap gap-3">
        <Button type="submit" busy={busy}>
          {t('common:save')}
        </Button>
        <ButtonLink to={saved ? `/settings/roles?role=${saved.id}` : '/settings/roles'} variant="secondary">
          {t('common:cancel')}
        </ButtonLink>
      </div>
    </form>
  );
}
