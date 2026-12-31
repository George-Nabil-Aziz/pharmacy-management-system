import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { CheckboxField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { ALLERGY_STATUSES, type Allergy, type PatientAllergies } from './allergy';
import { AllergyDialog, NewAllergyDialog } from './AllergyDialogs';
import { useBranchHeader } from './patients';
import { RecordedBy } from './RecordedBy';
import { StatusDialog } from './StatusDialog';
import { useMedicalData } from './useMedicalData';

const TONES = { Mild: 'neutral', Moderate: 'warning', Severe: 'danger', Unknown: 'neutral' } as const;

/** Allergies of a patient (US-07-04). The server records every reading, so they are read again only after a change. */
export function Allergies({ patientId, active }: { patientId: string; active: boolean }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const branch = useBranchHeader();
  const canManage = useCan('patients.medical.manage') && active;
  const path = `/patients/${patientId}`;
  const [includeInactive, setIncludeInactive] = useState(false);
  const [open, setOpen] = useState<{ dialog: 'new' | 'edit' | 'status'; id?: string } | { answer: 'NoKnownAllergies' | 'Unknown' } | null>(null);
  const allergies = useMedicalData<PatientAllergies>(patientId, 'allergies', { includeInactive: includeInactive ? 'true' : '' });
  const close = () => setOpen(null);
  const saved = async () => {
    close();
    await allergies.refetch();
  };
  const name = (a: Allergy) => (a.substanceText === '' ? t('removedText') : a.substanceText) ?? localName({ nameAr: a.ingredientNameAr, nameEn: a.ingredientNameEn }, format.language);
  const actions = {
    header: t('common:actions'),
    cell: (a: Allergy) => (
      <div className="flex flex-wrap gap-1">
        <Button variant="quiet" aria-label={t('allergies.editOf', { name: name(a) })} onClick={() => setOpen({ dialog: 'edit', id: a.id })}>
          {t('common:edit')}
        </Button>
        <Button variant="quiet" aria-label={t('changeStatusOf', { name: name(a) })} onClick={() => setOpen({ dialog: 'status', id: a.id })}>
          {t('changeStatus')}
        </Button>
      </div>
    ),
  };
  return (
    <Section
      title={t('allergies.title')}
      actions={
        canManage &&
        allergies.data && (
          <Button variant="secondary" onClick={() => setOpen({ dialog: 'new' })}>
            {t('allergies.add')}
          </Button>
        )
      }
    >
      <QueryView query={allergies}>
        {({ allergyStatus, items }) => {
          const chosen = open && 'dialog' in open ? items.find((a) => a.id === open.id) : undefined;
          const answer = allergyStatus === 'NoKnownAllergies' ? 'Unknown' : 'NoKnownAllergies';
          return (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center gap-3">
                <Badge tone={allergyStatus === 'HasAllergies' ? 'danger' : allergyStatus === 'Unknown' ? 'warning' : 'good'}>{t(`allergies.patientStatuses.${allergyStatus}`)}</Badge>
                {canManage && allergyStatus !== 'HasAllergies' && (
                  <Button variant="quiet" onClick={() => setOpen({ answer })}>
                    {t(`allergies.answers.${answer}`)}
                  </Button>
                )}
              </div>
              <CheckboxField label={t('allergies.includeInactive')} checked={includeInactive} onChange={(e) => setIncludeInactive(e.target.checked)} />
              <DataTable
                caption={t('allergies.title')}
                rows={items}
                empty={t('allergies.empty')}
                columns={[
                  { header: t('allergies.substance'), cell: (a) => <bdi>{name(a)}</bdi> },
                  { header: t('allergies.severity'), cell: (a) => <Badge tone={TONES[a.severity]}>{t(`allergies.severities.${a.severity}`)}</Badge> },
                  { header: t('allergies.reaction'), cell: (a) => <bdi>{a.reaction}</bdi> },
                  { header: t('allergies.source'), cell: (a) => t(`allergies.sources.${a.source}`) },
                  {
                    header: t('common:status'),
                    cell: (a) => (
                      <>
                        {t(`allergies.statuses.${a.status}`)}
                        {a.statusReason && (
                          <span className="block text-sm text-muted">
                            <bdi>{a.statusReason === 'Duplicate after merge' ? t('allergies.duplicateAfterMerge') : a.statusReason}</bdi>
                          </span>
                        )}
                      </>
                    ),
                  },
                  {
                    header: t('recordedBy'),
                    cell: (a) => <RecordedBy name={a.recordedByName} at={a.recordedAt} />,
                  },
                  ...(canManage ? [actions] : []),
                ]}
              />
              {open && 'dialog' in open && open.dialog === 'new' && <NewAllergyDialog path={path} onSaved={saved} onClose={close} />}
              {open && 'dialog' in open && open.dialog === 'edit' && chosen && <AllergyDialog key={chosen.eTag} path={path} allergy={chosen} onReload={allergies.refetch} onSaved={saved} onClose={close} />}
              {open && 'dialog' in open && open.dialog === 'status' && chosen && (
                <StatusDialog
                  title={t('changeStatus')}
                  statuses={ALLERGY_STATUSES.filter((s) => s !== chosen.status).map((s) => ({ value: s, label: t(`allergies.statuses.${s}`) }))}
                  onSubmit={async (body) => {
                    await apiFetch(`${path}/allergies/${chosen.id}/status`, { method: 'POST', body, ...branch });
                    await saved();
                  }}
                  onClose={close}
                />
              )}
              {open && 'answer' in open && (
                <ConfirmDialog
                  title={t(`allergies.answers.${open.answer}`)}
                  confirmLabel={t('common:save')}
                  onClose={close}
                  onConfirm={async () => {
                    await apiFetch(`${path}/allergy-status`, { method: 'PUT', body: { allergyStatus: open.answer }, ...branch });
                    await saved();
                  }}
                >
                  <p>{t(`allergies.answersHelp.${open.answer}`)}</p>
                </ConfirmDialog>
              )}
            </div>
          );
        }}
      </QueryView>
    </Section>
  );
}
