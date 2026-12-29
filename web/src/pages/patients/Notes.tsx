import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDateTime } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { useBranchHeader } from './patients';
import { useMedicalData } from './useMedicalData';

export interface PatientNote {
  id: string;
  /** Empty when the patient was anonymized. */
  text: string;
  amendsNoteId: string | null;
  isAmended: boolean;
  authorName: string;
  createdAt: string;
}

/** Restricted notes of pharmacists (US-07-09). A note never changes; a correction is written beneath it. */
export function Notes({ patientId, active }: { patientId: string; active: boolean }) {
  const { t } = useTranslation('patients');
  const format = useFormatSettings();
  const canManage = useCan('patients.medical.manage') && active;
  const notes = useMedicalData<{ items: PatientNote[] }>(patientId, 'notes');
  const [writing, setWriting] = useState<{ amends?: PatientNote } | null>(null);
  return (
    <Section
      title={t('notes.title')}
      actions={
        canManage &&
        notes.data && (
          <Button variant="secondary" onClick={() => setWriting({})}>
            {t('notes.add')}
          </Button>
        )
      }
    >
      <QueryView query={notes}>
        {({ items }) =>
          items.length === 0 ? (
            <p className="rounded-md border border-line bg-surface p-6 text-center text-muted">{t('notes.empty')}</p>
          ) : (
            <ul className="space-y-3">
              {items.map((n) => (
                <li key={n.id} className={`rounded-md border border-line bg-surface p-4 ${n.amendsNoteId ? 'ms-8' : ''}`}>
                  <p className="mb-2 flex flex-wrap items-center gap-2 text-sm text-muted">
                    <bdi>{n.authorName}</bdi>
                    <bdi>{formatDateTime(n.createdAt, format)}</bdi>
                    {n.amendsNoteId && <Badge tone="neutral">{t('notes.amendment')}</Badge>}
                    {n.isAmended && <Badge tone="warning">{t('notes.amended')}</Badge>}
                  </p>
                  <p dir="auto" className="break-words whitespace-pre-wrap">
                    {n.text || t('removedText')}
                  </p>
                  {canManage && (
                    <Button variant="quiet" aria-label={t('notes.amendOf', { author: n.authorName, date: formatDateTime(n.createdAt, format) })} onClick={() => setWriting({ amends: n })}>
                      {t('notes.amend')}
                    </Button>
                  )}
                </li>
              ))}
            </ul>
          )
        }
      </QueryView>
      {writing && (
        <NoteDialog
          path={`/patients/${patientId}/notes`}
          amends={writing.amends}
          onSaved={async () => {
            setWriting(null);
            await notes.refetch();
          }}
          onClose={() => setWriting(null)}
        />
      )}
    </Section>
  );
}

const NOTE = { max: 2000, code: 'PATIENTS.INVALID_NOTE' };
const schema = z.object({ text: z.string().trim().min(1, NOTE.code).max(NOTE.max, NOTE.code) });

function NoteDialog({ path, amends, onSaved, onClose }: { path: string; amends?: PatientNote; onSaved: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const { field, onSubmit, failure, busy } = useApiForm(schema, { text: '' }, async ({ text }) => {
    await apiFetch(path, { method: 'POST', body: { text, amendsNoteId: amends?.id ?? null }, ...branch });
    await onSaved();
  });
  return (
    <FormDialog title={t(amends ? 'notes.amend' : 'notes.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      {amends && (
        <blockquote dir="auto" className="border-s-4 border-line ps-3 break-words whitespace-pre-wrap text-muted">
          {amends.text}
        </blockquote>
      )}
      <p>{t(amends ? 'notes.amendHelp' : 'notes.help')}</p>
      <TextAreaField label={t('note')} maxLength={NOTE.max} {...field('text')} />
    </FormDialog>
  );
}
