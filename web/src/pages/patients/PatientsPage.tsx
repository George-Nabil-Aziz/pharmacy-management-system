import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useLocation, useNavigate } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ActiveBadge } from '../../ui/Badge';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { CheckboxField, SearchField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { PATIENTS, searchParams, type PatientListItem } from './patients';

interface Search {
  text: string;
  includeInactive?: boolean;
  page?: number;
}

/**
 * Search of patients (US-07-02); without a search there is no list. What was typed is kept for Back, but not in the
 * address: names and phone numbers do not belong in the history of the browser.
 */
export function PatientsPage() {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const canManage = useCan('patients.profiles.manage');
  const navigate = useNavigate();
  const search = (useLocation().state as { search?: Search } | null)?.search ?? { text: '' };
  const change = (changes: Partial<Search>) => void navigate('.', { replace: true, state: { search: { ...search, page: 1, ...changes } } });
  const params = searchParams(search.text);
  const patients = useQuery({
    queryKey: [...PATIENTS, 'list', search],
    queryFn: () => apiFetch<Page<PatientListItem>>(withQuery('/patients', { ...params, includeInactive: search.includeInactive ? 'true' : '', page: search.page })),
    placeholderData: keepPreviousData,
    staleTime: 0,
    enabled: params !== null,
  });
  return (
    <>
      <PageHeader title={t('title')}>{canManage && <ButtonLink to="/patients/new">{t('new')}</ButtonLink>}</PageHeader>
      <div role="search" className="mb-4 max-w-xl space-y-3">
        <SearchField label={t('search')} value={search.text} onSearch={(text) => change({ text })} />
        <CheckboxField label={t('includeInactive')} checked={search.includeInactive ?? false} onChange={(e) => change({ includeInactive: e.target.checked })} />
      </div>
      {params === null ? (
        <p className="text-muted">{t(search.text ? 'phoneTooShort' : 'searchFirst')}</p>
      ) : (
        <QueryView query={patients}>
          {(page) => (
            <>
              <DataTable
                caption={t('title')}
                rows={page.items}
                empty={t('empty')}
                columns={[
                  {
                    header: t('fullName'),
                    cell: (p) => (
                      <Link to={`/patients/${p.id}`} className="text-accent underline">
                        <bdi>{p.fullName}</bdi>
                      </Link>
                    ),
                  },
                  { header: t('patientCode'), cell: (p) => <bdi dir="ltr">{p.patientCode}</bdi> },
                  { header: t('mobilePhone'), cell: (p) => <bdi dir="ltr">{p.maskedPhone}</bdi> },
                  { header: t('age'), numeric: true, cell: (p) => p.ageYears !== null && formatNumber(p.ageYears, format) },
                  { header: t('common:status'), cell: (p) => <ActiveBadge active={p.status === 'Active'} /> },
                ]}
              />
              <Pagination page={page} onPage={(number) => change({ page: number })} />
            </>
          )}
        </QueryView>
      )}
    </>
  );
}
