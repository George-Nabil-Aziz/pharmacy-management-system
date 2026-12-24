import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { asText, orNull, requiredText, wholeText } from '../../lib/fields';
import { localName } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { usePreferences } from '../../stores/preferences';
import { ActiveBadge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { CATALOG, categoryPaths, flatten, referencePath, useCategories, type Category } from './catalog';
import { ReferenceActions } from './ReferenceActions';

const PATH = referencePath('categories');
const MAX_LEVEL = 3;

/** The categories of the medicines, at most three levels deep (US-03-02). */
export function CategoryTree() {
  const { t } = useTranslation('catalog');
  const queries = useQueryClient();
  const canManage = useCan('catalog.reference-data.manage');
  const tree = useCategories();
  /** The edited category, or the parent of a new one (empty for the top level). */
  const [open, setOpen] = useState<{ edit: string } | { under: string } | null>(null);
  const refresh = () => queries.invalidateQueries({ queryKey: CATALOG });
  return (
    <>
      {canManage && (
        <div className="mb-4">
          <Button onClick={() => setOpen({ under: '' })}>{t('reference.add.categories')}</Button>
        </div>
      )}
      <QueryView query={tree}>
        {(categories) => {
          const edited = open && 'edit' in open ? flatten(categories).find((c) => c.id === open.edit) : undefined;
          return (
            <>
              {categories.length === 0 ? (
                <p className="rounded-md border border-line bg-surface p-6 text-center text-muted">{t('reference.empty')}</p>
              ) : (
                <div className="rounded-md border border-line bg-surface p-4">
                  <Branch categories={categories} canManage={canManage} onEdit={(id) => setOpen({ edit: id })} onAdd={(id) => setOpen({ under: id })} onChanged={refresh} />
                </div>
              )}
              {open && (
                <CategoryDialog
                  key={edited?.etag}
                  tree={categories}
                  item={edited}
                  parentId={edited ? parentOf(categories, edited.id) : 'under' in open ? open.under : ''}
                  onChanged={refresh}
                  onClose={() => setOpen(null)}
                />
              )}
            </>
          );
        }}
      </QueryView>
    </>
  );
}

const parentOf = (tree: Category[], id: string) => flatten(tree).find((c) => c.children.some((child) => child.id === id))?.id ?? '';

interface BranchProps {
  categories: Category[];
  canManage: boolean;
  onEdit: (id: string) => void;
  onAdd: (parentId: string) => void;
  onChanged: () => Promise<unknown>;
}

function Branch({ categories, ...shared }: BranchProps) {
  const { t } = useTranslation('catalog');
  const language = usePreferences((s) => s.language);
  const { canManage, onEdit, onAdd, onChanged } = shared;
  return (
    <ul className="space-y-1">
      {categories.map((c) => (
        <li key={c.id}>
          <div className="flex flex-wrap items-center gap-2 py-1">
            <bdi className="me-2">{localName(c, language)}</bdi>
            {!c.isActive && <ActiveBadge active={false} />}
            {canManage && (
              <>
                <ReferenceActions item={c} path={PATH} actions={[c.isActive ? 'deactivate' : 'reactivate', 'delete']} onEdit={() => onEdit(c.id)} onChanged={onChanged} />
                {c.isActive && c.level < MAX_LEVEL && (
                  <Button variant="quiet" aria-label={t('reference.addUnderOf', { name: localName(c, language) })} onClick={() => onAdd(c.id)}>
                    {t('reference.addUnder')}
                  </Button>
                )}
              </>
            )}
          </div>
          {c.children.length > 0 && (
            <div className="ms-3 border-s border-line ps-4">
              <Branch categories={c.children} {...shared} />
            </div>
          )}
        </li>
      ))}
    </ul>
  );
}

const schema = z.object({ nameAr: z.string(), nameEn: requiredText, parentId: z.string(), sortOrder: wholeText(0, 1_000_000) });

function CategoryDialog({ tree, item, parentId, onChanged, onClose }: { tree: Category[]; item?: Category; parentId: string; onChanged: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('catalog');
  const language = usePreferences((s) => s.language);
  const paths = categoryPaths(tree, language);
  const own = item ? flatten([item]).map((c) => c.id) : [];
  const parents = flatten(tree).filter((c) => (c.isActive || c.id === parentId) && c.level < MAX_LEVEL && !own.includes(c.id));
  const { field, onSubmit, failure, busy } = useApiForm(schema, { nameAr: asText(item?.nameAr), nameEn: asText(item?.nameEn), parentId, sortOrder: asText(item?.sortOrder) }, async (values) => {
    const body = { ...values, parentId: orNull(values.parentId), sortOrder: Number(values.sortOrder) };
    await apiFetch(item ? `${PATH}/${item.id}` : PATH, { method: item ? 'PUT' : 'POST', body, ifMatch: item?.etag });
    onClose();
    await onChanged();
  });
  return (
    <FormDialog title={t(item ? 'common:edit' : 'reference.add.categories')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onChanged}>
      <TextField label={t('nameAr')} dir="rtl" maxLength={100} {...field('nameAr')} />
      <TextField label={t('nameEn')} dir="ltr" maxLength={100} {...field('nameEn')} />
      <SelectField label={t('reference.parent')} {...field('parentId')}>
        <option value="">{t('reference.topLevel')}</option>
        {parents.map((c) => (
          <option key={c.id} value={c.id}>
            {paths.get(c.id)}
          </option>
        ))}
      </SelectField>
      <TextField label={t('reference.sortOrder')} hint={t('reference.sortOrderHint')} dir="ltr" inputMode="numeric" {...field('sortOrder')} />
    </FormDialog>
  );
}
