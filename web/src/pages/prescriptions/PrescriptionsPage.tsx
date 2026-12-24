import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { toWesternDigits } from '../../lib/format';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import type { Page } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { PrescriptionFilters } from './PrescriptionFilters';
import { prescriptionsKey, prescriptionsPage, prescriptionsPath, type PrescriptionListItem } from './prescriptions';
import { PrescriptionTable } from './PrescriptionTable';

const FILTERS = ['status', 'hasRemaining', 'sort', 'patientId', 'prescriberId', 'dateFrom', 'dateTo', 'createdFrom', 'createdTo', 'page'];

/** The prescriptions of a branch (US-08-09). */
export function PrescriptionsPage() {
  const { t } = useTranslation('prescriptions');
  const { branchId } = useParams() as { branchId: string };
  const canCreate = useCan('prescriptions.prescriptions.create');
  const { get, set } = useUrlFilters();
  const filters = { ...Object.fromEntries(FILTERS.map((name) => [name, get(name)])), number: toWesternDigits(get('number')).toUpperCase() };
  const prescriptions = useQuery({
    queryKey: [...prescriptionsKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<PrescriptionListItem>>(withQuery(prescriptionsPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')}>
        <ButtonLink to="/prescribers" variant="secondary">
          {t('prescribers.title')}
        </ButtonLink>
        {canCreate && <ButtonLink to={`${prescriptionsPage(branchId)}/new`}>{t('new')}</ButtonLink>}
      </PageHeader>
      <PrescriptionFilters />
      <QueryView query={prescriptions}>{(page) => <PrescriptionTable page={page} onPage={(number) => set({ page: String(number) })} />}</QueryView>
    </>
  );
}
