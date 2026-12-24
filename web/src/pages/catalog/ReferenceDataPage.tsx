import { useTranslation } from 'react-i18next';
import { Navigate, NavLink, useParams } from 'react-router';
import { PageHeader } from '../../ui/PageHeader';
import { CategoryTree } from './CategoryTree';
import { ReferenceList } from './ReferenceList';
import { TaxCategories } from './TaxCategories';

const LISTS = ['categories', 'manufacturers', 'active-ingredients', 'dosage-forms', 'tax-categories'] as const;

/** The lists the medicines are described with (US-03-01…03). */
export function ReferenceDataPage() {
  const { t } = useTranslation('catalog');
  const params = useParams();
  const list = LISTS.find((l) => l === params.list);
  if (!list) return <Navigate to="/catalog/reference-data/categories" replace />;
  return (
    <>
      <PageHeader title={t('reference.title')} description={t('reference.help')} />
      <nav aria-label={t('reference.title')} className="mb-6 flex flex-wrap gap-1 border-b border-line pb-2">
        {LISTS.map((l) => (
          <NavLink key={l} to={`/catalog/reference-data/${l}`} className={({ isActive }) => `rounded-md px-3 py-2 ${isActive ? 'bg-accent-soft font-semibold' : 'hover:bg-accent-soft'}`}>
            {t(`reference.lists.${l}`)}
          </NavLink>
        ))}
      </nav>
      {list === 'categories' ? <CategoryTree /> : list === 'tax-categories' ? <TaxCategories /> : <ReferenceList key={list} kind={list} />}
    </>
  );
}
