import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { asText, orNull, requiredText, wholeOrNull, wholeText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { CONDITION_STATUSES, type Condition } from './condition';
import { useBranchHeader } from './patients';
import { RecordedBy } from './RecordedBy';
import { StatusDialog } from './StatusDialog';
import { useMedicalData } from './useMedicalData';

const TONES = { Active: 'warning', Resolved: 'neutral', EnteredInError: 'neutral' } as const;

/** Chronic conditions that the patient reported (US-07-08). */
export function Conditions({ patientId, active }: { patientId: string; active: boolean }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const canManage = useCan('patients.medical.manage') && active;
  const conditions = useMedicalData<{ items: Condition[] }>(patientId, 'conditions');
  const [open, setOpen] = useState<{ dialog: 'new' | 'edit' | 'status'; id?: string } | null>(null);
  const path = `/patients/${patientId}/conditions`;
  const close = () => setOpen(null);
  const saved = async () => {
    close();
    await conditions.refetch();
  };
  const actions = {
    header: t('common:actions'),
    cell: (c: Condition) => (
      <div className="flex flex-wrap gap-1">
        <Button variant="quiet" aria-label={t('conditions.editOf', { name: c.name })} onClick={() => setOpen({ dialog: 'edit', id: c.id })}>
          {t('common:edit')}
        </Button>
        <Button variant="quiet" aria-label={t('changeStatusOf', { name: c.name })} onClick={() => setOpen({ dialog: 'status', id: c.id })}>
          {t('changeStatus')}
        </Button>
      </div>
    ),
  };
  return (
    <Section
      title={t('conditions.title')}
      actions={
        canManage &&
        conditions.data && (
          <Button variant="secondary" onClick={() => setOpen({ dialog: 'new' })}>
            {t('conditions.add')}
          </Button>
        )
      }
    >
      <QueryView query={conditions}>
        {({ items }) => {
          const chosen = items.find((c) => c.id === open?.id);
          return (
            <>
              <DataTable
                caption={t('conditions.title')}
                rows={items}
                empty={t('conditions.empty')}
                columns={[
                  { header: t('conditions.name'), cell: (c) => (c.name ? <bdi>{c.name}</bdi> : t('removedText')) },
                  { header: t('conditions.code'), cell: (c) => c.code && <bdi dir="ltr">{[c.codeSystem, c.code].filter(Boolean).join(' ')}</bdi> },
                  { header: t('conditions.onsetYear'), cell: (c) => c.onsetYear && <bdi>{c.onsetYear}</bdi> },
                  {
                    header: t('common:status'),
                    cell: (c) => (
                      <>
                        <Badge tone={TONES[c.status]}>{t(`conditions.statuses.${c.status}`)}</Badge>
                        {c.statusReason && (
                          <span className="block text-sm text-muted">
                            <bdi>{c.statusReason}</bdi>
                          </span>
                        )}
                      </>
                    ),
                  },
                  { header: t('recordedBy'), cell: (c) => <RecordedBy name={c.recordedByName} at={c.recordedAt} /> },
                  ...(canManage ? [actions] : []),
                ]}
              />
              {open?.dialog === 'new' && <ConditionDialog path={path} onSaved={saved} onClose={close} />}
              {open?.dialog === 'edit' && chosen && <ConditionDialog key={chosen.eTag} path={path} condition={chosen} onReload={conditions.refetch} onSaved={saved} onClose={close} />}
              {open?.dialog === 'status' && chosen && (
                <StatusDialog
                  title={t('changeStatus')}
                  statuses={CONDITION_STATUSES.filter((s) => s !== chosen.status).map((s) => ({ value: s, label: t(`conditions.statuses.${s}`) }))}
                  onSubmit={async (body) => {
                    await apiFetch(`${path}/${chosen.id}/status`, { method: 'POST', body, ...branch });
                    await saved();
                  }}
                  onClose={close}
                />
              )}
            </>
          );
        }}
      </QueryView>
    </Section>
  );
}

const schema = z.object({ name: requiredText, code: z.string(), codeSystem: z.string(), onsetYear: wholeText(1890, 2100, 'PATIENTS.INVALID_CONDITION') });

interface DialogProps {
  path: string;
  condition?: Condition;
  onReload?: () => unknown;
  onSaved: () => Promise<unknown>;
  onClose: () => void;
}

function ConditionDialog({ path, condition: c, onReload, onSaved, onClose }: DialogProps) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const { field, onSubmit, failure, busy } = useApiForm(
    schema,
    { name: asText(c?.name), code: asText(c?.code), codeSystem: asText(c?.codeSystem), onsetYear: asText(c?.onsetYear) },
    async (v) => {
      const body = { name: v.name, code: orNull(v.code), codeSystem: orNull(v.codeSystem), onsetYear: wholeOrNull(v.onsetYear) };
      await apiFetch(c ? `${path}/${c.id}` : path, { method: c ? 'PUT' : 'POST', body, ifMatch: c?.eTag, ...branch });
      await onSaved();
    },
  );
  return (
    <FormDialog title={t(c ? 'conditions.edit' : 'conditions.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <TextField label={t('conditions.name')} hint={t('conditions.nameHint')} dir="auto" autoComplete="off" maxLength={200} {...field('name')} />
      <TextField label={t('conditions.onsetYear')} dir="ltr" inputMode="numeric" maxLength={4} {...field('onsetYear')} />
      <TextField label={t('conditions.code')} hint={t('conditions.codeHint')} dir="ltr" autoComplete="off" maxLength={20} {...field('code')} />
      <TextField label={t('conditions.codeSystem')} dir="ltr" autoComplete="off" maxLength={30} {...field('codeSystem')} />
    </FormDialog>
  );
}
