import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { z } from 'zod';
import { apiFetchWithEtag } from '../../api/client';
import { loadMe } from '../../auth/actions';
import { useCan } from '../../auth/session';
import { useApiForm } from '../../lib/useApiForm';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ContactFields } from './ContactFields';
import { contactFields, filled, optional } from './profile';
import { RecordForm } from '../../ui/RecordForm';

const TIME_ZONES = Intl.supportedValuesOf('timeZone');

const schema = z.object({
  ...contactFields,
  code: z.string().trim().toUpperCase().regex(/^[A-Z][A-Z0-9]{2,7}$/, 'ORG.BRANCH_CODE_INVALID'),
  timeZone: z.string().trim().min(1, 'COMMON.REQUIRED'),
  licenseNumber: optional(50, 'ORG.LICENSE_FIELDS_INVALID'),
  licenseIssuer: optional(150, 'ORG.LICENSE_FIELDS_INVALID'),
  licenseExpiryDate: z.string(),
});
type Branch = { [K in keyof z.infer<typeof schema>]: string | null };
const FIELDS = Object.keys(schema.shape) as (keyof Branch)[];

/** The branch profile (US-02-06). */
export function BranchPage() {
  const { t } = useTranslation('organization');
  const { branchId } = useParams() as { branchId: string };
  const { query, version, reload, saved } = useRecord<Branch>([['branch', branchId], 'profile'], `/branches/${branchId}`);
  return (
    <>
      <PageHeader title={t('branchTitle')} />
      <QueryView query={query}>{(record) => <BranchForm key={`${branchId}${version}`} path={`/branches/${branchId}`} record={record} onReload={reload} onSaved={saved} />}</QueryView>
    </>
  );
}

interface FormProps {
  path: string;
  record: Versioned<Branch> & { justSaved?: boolean };
  onReload: () => unknown;
  onSaved: (record: Versioned<Branch> & { justSaved: boolean }) => void;
}

function BranchForm({ path, record: { data, etag, justSaved = false }, onReload, onSaved }: FormProps) {
  const { t } = useTranslation('organization');
  const { field, onSubmit, failure, busy, form } = useApiForm(schema, filled(data, FIELDS), async (values) => {
    const body = { ...values, licenseExpiryDate: values.licenseExpiryDate || null };
    onSaved({ ...(await apiFetchWithEtag<Branch>(path, { method: 'PUT', body, ifMatch: etag ?? undefined })), justSaved: true });
    await loadMe().catch(() => undefined); // the header and the time zone of every page come from there
  });
  return (
    <RecordForm onSubmit={onSubmit} failure={failure} busy={busy} canEdit={useCan('org.branches.update')} onReload={onReload} saved={justSaved} isDirty={form.formState.isDirty}>
      <ContactFields field={field} />
      <TextField label={t('code')} hint={t('codeHint')} dir="ltr" {...field('code')} />
      <TextField label={t('timeZone')} hint={t('timeZoneHint')} dir="ltr" list="time-zones" {...field('timeZone')} />
      <datalist id="time-zones">
        {TIME_ZONES.map((z) => (
          <option key={z} value={z} />
        ))}
      </datalist>
      <TextField label={t('licenseNumber')} dir="ltr" {...field('licenseNumber')} />
      <TextField label={t('licenseIssuer')} {...field('licenseIssuer')} />
      <TextField label={t('licenseExpiryDate')} type="date" {...field('licenseExpiryDate')} />
    </RecordForm>
  );
}
