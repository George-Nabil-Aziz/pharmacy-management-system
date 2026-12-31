import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { useApiForm } from '../../lib/useApiForm';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { TextAreaField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { UnsavedForm } from '../../ui/UnsavedWarning';
import { supplierBody, SUPPLIERS, supplierSchema, supplierValues, type Supplier } from './suppliers';

export function NewSupplierPage() {
  const { t } = useTranslation('suppliers');
  return (
    <>
      <PageHeader title={t('new')} />
      <SupplierForm />
    </>
  );
}

export function EditSupplierPage() {
  const { t } = useTranslation('suppliers');
  const { supplierId } = useParams() as { supplierId: string };
  const { query, version, reload } = useRecord<Supplier>([...SUPPLIERS, 'edit', supplierId], `/suppliers/${supplierId}`);
  return (
    <>
      <PageHeader title={t('edit')} />
      <QueryView query={query}>{(record) => <SupplierForm key={version} record={record} onReload={reload} />}</QueryView>
    </>
  );
}

/** Creates a supplier, or edits `record`. */
function SupplierForm({ record, onReload }: { record?: Versioned<Supplier>; onReload?: () => unknown }) {
  const { t } = useTranslation('suppliers');
  const navigate = useNavigate();
  const queries = useQueryClient();
  // Without it the server never shows the limit, and keeps it when the supplier is saved.
  const seesCredit = useCan('procurement.supplier-ledger.read');
  const { field, onSubmit, failure, busy, form } = useApiForm(supplierSchema, supplierValues(record?.data), async (values) => {
    const { id } = await apiFetch<Supplier>(record ? `/suppliers/${record.data.id}` : '/suppliers', { method: record ? 'PUT' : 'POST', body: supplierBody(values), ifMatch: record?.etag ?? undefined });
    await navigate(`/suppliers/${id}`, { state: { message: record ? 'saved' : 'created' } });
    void queries.invalidateQueries({ queryKey: SUPPLIERS });
  });
  return (
    <form onSubmit={onSubmit} noValidate className="max-w-4xl space-y-4">
      <UnsavedForm unsaved={form.formState.isDirty && !busy} />
      <ErrorAlert error={failure} onReload={onReload} />
      <div className="grid items-start gap-4 sm:grid-cols-2">
        <TextField label={t('nameAr')} dir="rtl" maxLength={200} {...field('nameAr')} />
        <TextField label={t('nameEn')} dir="ltr" maxLength={200} {...field('nameEn')} />
        <TextField label={t('code')} hint={record ? undefined : t('codeHint')} dir="ltr" maxLength={20} {...field('code')} />
        <TextField label={t('phone')} type="tel" dir="ltr" {...field('phone')} />
        <TextField label={t('email')} type="email" dir="ltr" maxLength={254} {...field('email')} />
        <TextField label={t('address')} maxLength={500} {...field('address')} />
        <TextField label={t('taxRegistrationNumber')} hint={t('taxHint')} dir="ltr" inputMode="numeric" {...field('taxRegistrationNumber')} />
        <TextField label={t('commercialRegistrationNumber')} dir="ltr" maxLength={50} {...field('commercialRegistrationNumber')} />
        <TextField label={t('paymentTermsDays')} hint={t('paymentTermsHint')} dir="ltr" inputMode="numeric" {...field('paymentTermsDays')} />
        {seesCredit && <TextField label={t('creditLimitInput')} hint={t('creditLimitHint')} dir="ltr" inputMode="decimal" {...field('creditLimit')} />}
      </div>
      <TextAreaField label={t('notes')} maxLength={1000} {...field('notes')} />
      <div className="flex flex-wrap gap-3">
        <Button type="submit" busy={busy}>
          {t(record ? 'common:save' : 'create')}
        </Button>
        <ButtonLink to={record ? `/suppliers/${record.data.id}` : '/suppliers'} variant="secondary">
          {t('common:cancel')}
        </ButtonLink>
      </div>
    </form>
  );
}
