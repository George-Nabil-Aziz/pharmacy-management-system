import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { SelectField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { EXPORTS, type FileExport } from '../exports/exports';

interface Props {
  /** Of the page; empty values do not filter. */
  filter: Record<string, string>;
  onStarted: () => void;
  onClose: () => void;
}

/** Everything that the search finds as a file, made in the background (US-10-05). */
export function ExportDialog({ filter, onStarted, onClose }: Props) {
  const { t } = useTranslation('audit');
  const queries = useQueryClient();
  const { field, onSubmit, failure, busy } = useApiForm(z.object({ format: z.enum(['csv', 'jsonl']) }), { format: 'csv' }, async ({ format }) => {
    const { eventCodes, ...rest } = Object.fromEntries(Object.entries(filter).filter(([, value]) => value !== ''));
    await apiFetch<FileExport>('/audit/exports', { method: 'POST', body: { format, filter: { ...rest, ...(eventCodes && { eventCodes: [eventCodes] }) } } });
    void queries.invalidateQueries({ queryKey: EXPORTS });
    onStarted();
    onClose();
  });
  return (
    <FormDialog title={t('export.title')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('export.start')}>
      <p>{t('export.help')}</p>
      <SelectField label={t('export.format')} {...field('format')}>
        <option value="csv">{t('export.formats.csv')}</option>
        <option value="jsonl">{t('export.formats.jsonl')}</option>
      </SelectField>
    </FormDialog>
  );
}
