import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApiForm } from '../../lib/useApiForm';
import { SelectField, TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { REASON } from './patients';

interface Props {
  title: string;
  /** The statuses to choose from, with their texts. */
  statuses: { value: string; label: string }[];
  onSubmit: (body: { status: string; reason: string }) => Promise<unknown>;
  onClose: () => void;
}

const schema = z.object({ status: z.string(), reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code) });

/** Medical records are never deleted: one that no longer applies or was a mistake gets another status, with a reason. */
export function StatusDialog({ title, statuses, onSubmit, onClose }: Props) {
  const { t } = useTranslation('patients');
  const form = useApiForm(schema, { status: statuses[0].value, reason: '' }, onSubmit);
  return (
    <FormDialog title={title} onSubmit={form.onSubmit} failure={form.failure} busy={form.busy} onClose={onClose}>
      <SelectField label={t('newStatus')} {...form.field('status')}>
        {statuses.map((s) => (
          <option key={s.value} value={s.value}>
            {s.label}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('common:reason')} maxLength={REASON.max} {...form.field('reason')} />
    </FormDialog>
  );
}
