import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, hasCode } from '../../api/client';
import { useCan } from '../../auth/session';
import { requiredText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { Section } from '../../ui/Section';
import { ExportStarted } from '../exports/ExportStarted';
import { REASON, useBranchHeader, type Patient } from './patients';

/** What the owner does when a patient asks for a copy of their data or to be forgotten (US-07-16, US-07-17). */
export function DataRequests({ patient: p, onAnonymized }: { patient: Patient; onAnonymized: () => Promise<unknown> }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const [canExport, canAnonymize] = [useCan('patients.data.export'), useCan('patients.data.anonymize')];
  const keyFor = useIdempotencyKey();
  const [open, setOpen] = useState<'export' | 'anonymize' | null>(null);
  const [requested, setRequested] = useState(0);
  const offersAnonymize = canAnonymize && (p.status === 'Active' || p.status === 'Inactive');
  if (!canExport && !offersAnonymize) return null;
  const path = `/patients/${p.id}`;
  return (
    <Section title={t('requests.title')}>
      <div className="space-y-3 rounded-md border border-line bg-surface p-4">
        <p className="text-muted">{t('requests.help')}</p>
        {requested > 0 && <ExportStarted />}
        <div className="flex flex-wrap gap-3">
          {canExport && (
            <Button variant="secondary" onClick={() => setOpen('export')}>
              {t('requests.export')}
            </Button>
          )}
          {offersAnonymize && (
            <Button variant="danger" onClick={() => setOpen('anonymize')}>
              {t('requests.anonymize')}
            </Button>
          )}
        </div>
      </div>
      {open === 'export' && (
        <ConfirmDialog
          title={t('requests.export')}
          confirmLabel={t('requests.exportConfirm')}
          onClose={() => setOpen(null)}
          onConfirm={async () => {
            await apiFetch(`${path}/exports`, { method: 'POST', idempotencyKey: keyFor(requested), ...branch });
            setRequested(requested + 1);
          }}
        >
          <p>{t('requests.exportHelp')}</p>
        </ConfirmDialog>
      )}
      {open === 'anonymize' && (
        <AnonymizeDialog
          path={path}
          code={p.patientCode}
          onDone={async () => {
            setOpen(null);
            await onAnonymized();
          }}
          onClose={() => setOpen(null)}
        />
      )}
    </Section>
  );
}

const schema = z.object({ confirmationCode: requiredText, reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code) });

function AnonymizeDialog({ path, code, onDone, onClose }: { path: string; code: string; onDone: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('patients');
  const keyFor = useIdempotencyKey();
  const { field, onSubmit, failure, busy } = useApiForm(schema, { confirmationCode: '', reason: '' }, async (body) => {
    await apiFetch(`${path}/anonymize`, { method: 'POST', body, idempotencyKey: keyFor(JSON.stringify(body)) });
    await onDone();
  });
  const blocked = hasCode(failure, 'PATIENTS.ANONYMIZATION_NOT_PERMITTED') ? ((failure.extensions.blockingReasons as string[] | undefined) ?? []) : [];
  return (
    <FormDialog title={t('requests.anonymize')} submitLabel={t('requests.anonymizeConfirm')} danger onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      {blocked.length > 0 && (
        <ul className="list-disc space-y-1 ps-6">
          {blocked.map((reason) => (
            <li key={reason}>{t(`requests.blocking.${reason}`)}</li>
          ))}
        </ul>
      )}
      <Alert tone="warning">{t('requests.anonymizeFinal')}</Alert>
      <p>{t('requests.anonymizeCleared')}</p>
      <p>{t('requests.anonymizeKept')}</p>
      <TextField label={t('requests.confirmationCode', { code: `\u2066${code}\u2069` })} dir="ltr" autoComplete="off" {...field('confirmationCode')} />
      <TextAreaField label={t('common:reason')} hint={t('requests.reasonHint')} maxLength={REASON.max} {...field('reason')} />
    </FormDialog>
  );
}
