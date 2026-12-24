import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { asText, decimalText, requiredText } from '../../lib/fields';
import { formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ActiveBadge, Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { CheckboxField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { CATALOG, referencePath, useTaxCategories, type TaxCategory } from './catalog';
import { ReferenceActions } from './ReferenceActions';

const PATH = referencePath('tax-categories');

/** Tax rates and the one new medicines get (US-03-03). A deactivated one cannot be used again: the server has no way back. */
export function TaxCategories() {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const canManage = useCan('settings.organization.manage');
  const categories = useTaxCategories();
  const [editing, setEditing] = useState<string | null>(null);
  const refresh = () => queries.invalidateQueries({ queryKey: CATALOG });
  const edited = categories.data?.find((c) => c.id === editing);
  return (
    <>
      <p className="mb-4 text-muted">{t('reference.taxHelp')}</p>
      {canManage && (
        <div className="mb-4">
          <Button onClick={() => setEditing('new')}>{t('reference.add.tax-categories')}</Button>
        </div>
      )}
      <QueryView query={categories}>
        {(rows) => (
          <DataTable
            caption={t('reference.lists.tax-categories')}
            rows={rows}
            empty={t('reference.empty')}
            columns={[
              { header: t('code'), cell: (c) => <bdi dir="ltr">{c.code}</bdi> },
              {
                header: t('reference.name'),
                cell: (c) => (
                  <>
                    <bdi className="me-2">{localName(c, format.language)}</bdi>
                    {c.isDefault && <Badge tone="good">{t('reference.default')}</Badge>}
                    {c.requiresReview && <Badge tone="warning">{t('reference.requiresReview')}</Badge>}
                  </>
                ),
              },
              { header: t('reference.rate'), numeric: true, cell: (c) => <bdi>{t('percent', { value: formatNumber(c.ratePercent, format) })}</bdi> },
              { header: t('common:status'), cell: (c) => <ActiveBadge active={c.isActive} /> },
              ...(canManage
                ? [
                    {
                      header: t('common:actions'),
                      cell: (c: TaxCategory) => (
                        <ReferenceActions item={c} path={PATH} actions={c.isActive && !c.isDefault ? ['set-default', 'deactivate'] : []} onEdit={() => setEditing(c.id)} onChanged={refresh} />
                      ),
                    },
                  ]
                : []),
            ]}
          />
        )}
      </QueryView>
      {editing && (editing === 'new' || edited) && <TaxDialog key={edited?.etag} item={edited} onChanged={refresh} onClose={() => setEditing(null)} />}
    </>
  );
}

const schema = z.object({
  code: z.string().trim().toUpperCase().regex(/^[A-Z0-9_]{2,20}$/, 'CATALOG.CODE_INVALID'),
  nameAr: z.string(),
  nameEn: requiredText,
  ratePercent: decimalText(2, 'COMMON.OUT_OF_RANGE').refine((v) => v !== '', 'COMMON.REQUIRED').refine((v) => Number(v) <= 100, 'COMMON.OUT_OF_RANGE'),
  requiresReview: z.boolean(),
});

function TaxDialog({ item, onChanged, onClose }: { item?: TaxCategory; onChanged: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('catalog');
  const { field, register, onSubmit, failure, busy } = useApiForm(
    schema,
    { code: asText(item?.code), nameAr: asText(item?.nameAr), nameEn: asText(item?.nameEn), ratePercent: asText(item?.ratePercent), requiresReview: item?.requiresReview ?? false },
    async (body) => {
      await apiFetch(item ? `${PATH}/${item.id}` : PATH, { method: item ? 'PUT' : 'POST', body, ifMatch: item?.etag });
      onClose();
      await onChanged();
    },
  );
  return (
    <FormDialog title={t(item ? 'common:edit' : 'reference.add.tax-categories')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onChanged}>
      <TextField label={t('code')} hint={t('reference.taxCodeHint')} dir="ltr" maxLength={20} {...field('code')} />
      <TextField label={t('nameAr')} dir="rtl" maxLength={100} {...field('nameAr')} />
      <TextField label={t('nameEn')} dir="ltr" maxLength={100} {...field('nameEn')} />
      <TextField label={t('reference.rate')} dir="ltr" inputMode="decimal" {...field('ratePercent')} />
      <CheckboxField label={t('reference.requiresReview')} {...register('requiresReview')} />
      {item && <p className="text-sm text-muted">{t('reference.rateHelp')}</p>}
    </FormDialog>
  );
}
