import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApiForm } from '../lib/useApiForm';
import { TextAreaField } from './Field';
import { FormDialog } from './FormDialog';

interface Props {
  title: string;
  /** Length of the reason and the error code of a wrong one, as the server has them. */
  rule: { min: number; max: number; code: string };
  /** Runs the action; an error it throws is shown in the dialog. */
  onSubmit: (reason: string) => Promise<unknown>;
  onClose: () => void;
  submitLabel?: string;
  danger?: boolean;
  children?: ReactNode;
}

/** Asks for the reason of an action before it runs. */
export function ReasonDialog({ title, rule, onSubmit, onClose, submitLabel, danger, children }: Props) {
  const { t } = useTranslation();
  const schema = z.object({ reason: z.string().trim().min(rule.min, rule.code).max(rule.max, rule.code) });
  const form = useApiForm(schema, { reason: '' }, ({ reason }) => onSubmit(reason));
  return (
    <FormDialog title={title} onSubmit={form.onSubmit} failure={form.failure} busy={form.busy} onClose={onClose} submitLabel={submitLabel ?? title} danger={danger}>
      {children}
      <TextAreaField label={t('reason')} maxLength={rule.max} {...form.field('reason')} />
    </FormDialog>
  );
}
