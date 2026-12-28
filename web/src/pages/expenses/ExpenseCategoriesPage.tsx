import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { requiredText } from '../../lib/fields';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ActiveBadge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { CATEGORIES, useExpenseCategories, type ExpenseCategory } from './expenses';

/** What the pharmacy spends money on (US-09-14). */
export function ExpenseCategoriesPage() {
  const { t } = useTranslation('expenses');
  const { language } = useFormatSettings();
  const queries = useQueryClient();
  const categories = useExpenseCategories();
  const [editing, setEditing] = useState<string | null>(null);
  const [toggling, setToggling] = useState<ExpenseCategory | null>(null);
  const refresh = () => queries.invalidateQueries({ queryKey: CATEGORIES });
  const edited = categories.data?.items.find((c) => c.id === editing);
  const action = toggling?.isActive ? 'deactivate' : 'reactivate';
  const actionOf = (label: string, c: ExpenseCategory) => t('categories.actionOf', { action: label, name: localName(c, language) });
  return (
    <>
      <PageHeader title={t('categories.title')} description={t('categories.help')}>
        <Button onClick={() => setEditing('new')}>{t('categories.add')}</Button>
      </PageHeader>
      <QueryView query={categories}>
        {({ items }) => (
          <DataTable
            caption={t('categories.title')}
            rows={items}
            empty={t('categories.empty')}
            columns={[
              { header: t('categories.nameAr'), cell: (c) => <bdi>{c.nameAr}</bdi> },
              { header: t('categories.nameEn'), cell: (c) => <bdi>{c.nameEn}</bdi> },
              { header: t('common:status'), cell: (c) => <ActiveBadge active={c.isActive} /> },
              {
                header: t('common:actions'),
                cell: (c) => (
                  <div className="flex flex-wrap gap-1">
                    <Button variant="quiet" aria-label={actionOf(t('common:edit'), c)} onClick={() => setEditing(c.id)}>
                      {t('common:edit')}
                    </Button>
                    <Button variant="quiet" aria-label={actionOf(t(c.isActive ? 'common:deactivate' : 'common:reactivate'), c)} onClick={() => setToggling(c)}>
                      {t(c.isActive ? 'common:deactivate' : 'common:reactivate')}
                    </Button>
                  </div>
                ),
              },
            ]}
          />
        )}
      </QueryView>
      {editing && (editing === 'new' || edited) && <CategoryDialog key={edited?.eTag} category={edited} onChanged={refresh} onClose={() => setEditing(null)} />}
      {toggling && (
        <ConfirmDialog
          title={t(`common:${action}`)}
          confirmLabel={t(`common:${action}`)}
          danger={toggling.isActive}
          onClose={() => setToggling(null)}
          onConfirm={async () => {
            await apiFetch(`/expense-categories/${toggling.id}/${toggling.isActive ? 'deactivate' : 'activate'}`, { method: 'POST' });
            await refresh();
          }}
        >
          <p>
            <bdi className="font-semibold">{localName(toggling, language)}</bdi>
          </p>
          <p>{t(`categories.confirm.${action}`)}</p>
        </ConfirmDialog>
      )}
    </>
  );
}

const schema = z.object({ nameAr: requiredText, nameEn: requiredText });

function CategoryDialog({ category, onChanged, onClose }: { category?: ExpenseCategory; onChanged: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('expenses');
  const { field, onSubmit, failure, busy } = useApiForm(schema, { nameAr: category?.nameAr ?? '', nameEn: category?.nameEn ?? '' }, async (body) => {
    await apiFetch(category ? `/expense-categories/${category.id}` : '/expense-categories', { method: category ? 'PUT' : 'POST', body, ifMatch: category?.eTag });
    onClose();
    await onChanged();
  });
  return (
    <FormDialog title={t(category ? 'common:edit' : 'categories.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onChanged}>
      <TextField label={t('categories.nameAr')} dir="rtl" maxLength={100} {...field('nameAr')} />
      <TextField label={t('categories.nameEn')} dir="ltr" maxLength={100} {...field('nameEn')} />
    </FormDialog>
  );
}
