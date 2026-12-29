import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { ButtonLink } from '../../ui/Button';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { PersonLine } from './Duplicates';
import { PATIENTS, type PatientListItem } from './patients';

interface Pair {
  first: PatientListItem;
  second: PatientListItem;
  matchReasons: ('SamePhone' | 'SameNameAndBirthYear')[];
}

/** Patients who may be registered twice (US-07-14). */
export function DuplicatesPage() {
  const { t, i18n } = useTranslation('patients');
  const [page, setPage] = useState(1);
  const pairs = useQuery({
    queryKey: [...PATIENTS, 'duplicates', page],
    queryFn: () => apiFetch<Page<Pair>>(withQuery('/patients/duplicate-candidates', { page })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const person = (p: PatientListItem) => (
    <Link to={`/patients/${p.id}`} className="text-accent underline">
      <PersonLine person={p} />
    </Link>
  );
  return (
    <>
      <PageHeader title={t('duplicates.title')} description={t('duplicates.listHelp')} />
      <QueryView query={pairs}>
        {(result) => (
          <>
            <DataTable
              caption={t('duplicates.title')}
              rows={result.items.map((pair) => ({ ...pair, id: `${pair.first.id} ${pair.second.id}` }))}
              empty={t('duplicates.empty')}
              columns={[
                { header: t('duplicates.first'), cell: (pair) => person(pair.first) },
                { header: t('duplicates.second'), cell: (pair) => person(pair.second) },
                { header: t('duplicates.reason'), cell: (pair) => pair.matchReasons.map((r) => t(`duplicates.reasons.${r}`)).join(i18n.language === 'ar' ? '، ' : ', ') },
                {
                  header: t('common:actions'),
                  // The older file stays unless somebody decides otherwise: its code may be on a card.
                  cell: (pair) => (
                    <ButtonLink to={`/patients/${pair.second.id}/merge?with=${pair.first.id}`} variant="secondary" aria-label={`${t('merge.compare')}: ${pair.first.fullName}, ${pair.second.fullName}`}>
                      {t('merge.compare')}
                    </ButtonLink>
                  ),
                },
              ]}
            />
            <Pagination page={result} onPage={setPage} />
          </>
        )}
      </QueryView>
    </>
  );
}
