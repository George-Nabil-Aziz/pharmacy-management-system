import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetchWithEtag } from '../../api/client';
import { useCan } from '../../auth/session';
import { useApiForm } from '../../lib/useApiForm';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ContactFields } from './ContactFields';
import { contactFields, digits, filled } from './profile';
import { RecordForm } from '../../ui/RecordForm';

const schema = z.object({
  legalName: z.string().trim().min(1, 'COMMON.REQUIRED').min(2, 'ORG.LEGAL_NAME_INVALID').max(250, 'ORG.LEGAL_NAME_INVALID'),
  ...contactFields,
  email: contactFields.email.min(1, 'COMMON.REQUIRED'),
  taxRegistrationNumber: digits.refine((v) => v === '' || /^\d{9}$/.test(v), 'ORG.TAX_REGISTRATION_NUMBER_INVALID'),
  commercialRegistrationNumber: digits.refine((v) => v === '' || /^[A-Za-z0-9/-]{1,30}$/.test(v), 'ORG.COMMERCIAL_REGISTRATION_INVALID'),
});
type Organization = { [K in keyof z.infer<typeof schema>]: string | null };
const FIELDS = Object.keys(schema.shape) as (keyof Organization)[];

/** The organization profile (US-02-05). */
export function OrganizationPage() {
  const { t } = useTranslation('organization');
  const { query, version, reload, saved } = useRecord<Organization>(['org', 'profile'], '/organization');
  return (
    <>
      <PageHeader title={t('organizationTitle')} />
      <QueryView query={query}>{(record) => <OrganizationForm key={version} record={record} onReload={reload} onSaved={saved} />}</QueryView>
    </>
  );
}

interface FormProps {
  record: Versioned<Organization> & { justSaved?: boolean };
  onReload: () => unknown;
  onSaved: (record: Versioned<Organization> & { justSaved: boolean }) => void;
}

function OrganizationForm({ record: { data, etag, justSaved = false }, onReload, onSaved }: FormProps) {
  const { t } = useTranslation('organization');
  const { field, onSubmit, failure, busy, form } = useApiForm(schema, filled(data, FIELDS), async (body) =>
    onSaved({ ...(await apiFetchWithEtag<Organization>('/organization', { method: 'PUT', body, ifMatch: etag ?? undefined })), justSaved: true }),
  );
  return (
    <RecordForm onSubmit={onSubmit} failure={failure} busy={busy} canEdit={useCan('org.organization.update')} onReload={onReload} saved={justSaved} isDirty={form.formState.isDirty}>
      <ContactFields field={field} />
      <TextField label={t('legalName')} {...field('legalName')} />
      <TextField label={t('taxRegistrationNumber')} hint={t('taxHint')} dir="ltr" inputMode="numeric" {...field('taxRegistrationNumber')} />
      <TextField label={t('commercialRegistrationNumber')} hint={t('notChecked')} dir="ltr" {...field('commercialRegistrationNumber')} />
    </RecordForm>
  );
}
