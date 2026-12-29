import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { Combobox } from '../../ui/Combobox';
import { DataTable } from '../../ui/DataTable';
import { TextAreaField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { PURPOSES, type ConsentHistory } from './consent';
import { patientChoices, PATIENTS, REASON, useBranchHeader, type Patient } from './patients';
import { usePersonDetails } from './personDetails';

interface File {
  patient: Patient;
  consents: ConsentHistory['effective'];
}

/** Compares two files of one person and merges the other one into this one (US-07-15). */
export function MergePage() {
  const { t } = useTranslation('patients');
  const { patientId } = useParams() as { patientId: string };
  const [search, setSearch] = useSearchParams();
  const [same, setSame] = useState(false);
  const other = search.get('with');
  return (
    <>
      <PageHeader title={t('merge.title')} />
      {other && other !== patientId ? (
        <Compare key={`${patientId} ${other}`} ids={[patientId, other]} />
      ) : (
        <div className="max-w-xl">
          <Combobox
            label={t('merge.choose')}
            hint={t('merge.chooseHint')}
            error={same || other ? t('merge.same') : undefined}
            value={null}
            onChange={(choice) => {
              setSame(choice?.id === patientId);
              if (choice && choice.id !== patientId) setSearch({ with: choice.id }, { replace: true });
            }}
            {...patientChoices}
          />
        </div>
      )}
    </>
  );
}

function Compare({ ids }: { ids: [target: string, source: string] }) {
  const files = useQuery({
    queryKey: [...PATIENTS, 'merge', ...ids],
    queryFn: () => Promise.all(ids.map(async (id): Promise<File> => ({ patient: await apiFetch<Patient>(`/patients/${id}`), consents: (await apiFetch<ConsentHistory>(`/patients/${id}/consents`)).effective }))),
    staleTime: Infinity, // what is confirmed is what was compared
    gcTime: 0,
    refetchOnReconnect: false,
  });
  return <QueryView query={files}>{([target, source]) => <MergeForm target={target} source={source} />}</QueryView>;
}

const schema = z.object({ reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code) });
const canMerge = (p: Patient) => p.status === 'Active' || p.status === 'Inactive';

function MergeForm({ target, source }: { target: File; source: File }) {
  const { t } = useTranslation('patients');
  const navigate = useNavigate();
  const queries = useQueryClient();
  const branch = useBranchHeader();
  const keyFor = useIdempotencyKey();
  const details = usePersonDetails();
  const unsaved = useRef(false);
  const { field, onSubmit, failure, busy, form } = useApiForm(schema, { reason: '' }, async ({ reason }) => {
    const body = { sourcePatientId: source.patient.id, reason };
    await apiFetch(`/patients/${target.patient.id}/merge`, { method: 'POST', body, idempotencyKey: keyFor(body), ...branch });
    unsaved.current = false;
    void queries.invalidateQueries({ queryKey: PATIENTS });
    await navigate(`/patients/${target.patient.id}`, { state: { message: 'merged' } });
  });
  const { isDirty } = form.formState;
  useEffect(() => {
    unsaved.current = isDirty;
  }, [isDirty]);
  if (!canMerge(target.patient) || !canMerge(source.patient)) return <Alert tone="warning">{t('merge.notPossible')}</Alert>;

  const [left, right] = [details(target.patient), details(source.patient)];
  const fields = [...new Set([...left, ...right].map((d) => d.field))];
  const rows = fields.map((id) => {
    const [stays, goes] = [left.find((d) => d.field === id), right.find((d) => d.field === id)];
    return { id, label: (stays ?? goes)!.label, dir: (stays ?? goes)!.dir, stays: stays?.value ?? null, goes: goes?.value ?? null };
  });
  rows.splice(2, 0, { id: 'status', label: t('common:status'), dir: undefined, stays: t(`statuses.${target.patient.status}`), goes: t(`statuses.${source.patient.status}`) });
  const value = (text: string | null, dir?: 'ltr') => (text === null ? <span className="text-muted">{t('notRecorded')}</span> : <bdi dir={dir}>{text}</bdi>);
  const disagreed = PURPOSES.filter((p) => target.consents[p] !== source.consents[p]);
  return (
    <form onSubmit={onSubmit} noValidate className="max-w-4xl space-y-6">
      <UnsavedWarning unsaved={unsaved} />
      <div className="space-y-3">
        <DataTable
          caption={t('merge.title')}
          rows={rows}
          empty=""
          columns={[
            { header: t('merge.detail'), cell: (r) => r.label },
            { header: t('merge.stays'), cell: (r) => value(r.stays, r.dir) },
            {
              header: t('merge.goes'),
              cell: (r) => (
                <span className="flex flex-wrap items-center gap-2">
                  {value(r.goes, r.dir)}
                  {r.id !== 'patientCode' && r.stays !== r.goes && <Badge tone="warning">{t('merge.differs')}</Badge>}
                </span>
              ),
            },
          ]}
        />
        <ButtonLink to={`/patients/${source.patient.id}/merge?with=${target.patient.id}`} replace state={{ keepsForm: true }} variant="secondary">
          {t('merge.swap')}
        </ButtonLink>
      </div>
      <Section title={t('merge.effects')}>
        <ul className="list-disc space-y-1 ps-6">
          <li>{t('merge.effectMedical')}</li>
          <li>{t('merge.effectDetails')}</li>
          <li>{t('merge.effectAllergies')}</li>
          {disagreed.map((purpose) => (
            <li key={purpose} className="font-semibold">
              {t('merge.effectConsent', { purpose: t(`consents.purposes.${purpose}`) })}
            </li>
          ))}
        </ul>
      </Section>
      <Alert tone="warning">{t('merge.final')}</Alert>
      <ErrorAlert error={failure} />
      <TextAreaField label={t('common:reason')} maxLength={REASON.max} {...field('reason')} />
      <div className="flex flex-wrap gap-3">
        <Button type="submit" variant="danger" busy={busy}>
          {t('merge.submit')}
        </Button>
        <ButtonLink to={`/patients/${target.patient.id}`} variant="secondary">
          {t('common:cancel')}
        </ButtonLink>
      </div>
    </form>
  );
}
