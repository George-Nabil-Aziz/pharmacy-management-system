import { Controller, useWatch, type UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { asText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { usePreferences } from '../../stores/preferences';
import { Combobox } from '../../ui/Combobox';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { referenceChoices } from '../catalog/catalog';
import { ALLERGY_STATUSES, SEVERITIES, SOURCES, type Allergy } from './allergy';
import { REASON, useBranchHeader } from './patients';

interface Props {
  /** `/patients/{id}` */
  path: string;
  onSaved: () => Promise<unknown>;
  onClose: () => void;
}

const SUBSTANCE = 'PATIENTS.ALLERGY_SUBSTANCE_REQUIRED';
const details = { severity: z.enum(SEVERITIES), source: z.enum(SOURCES), reaction: z.string() };

const newSchema = z
  .object({ kind: z.enum(['ingredient', 'text']), ingredient: z.object({ id: z.string(), label: z.string() }).nullable(), substanceText: z.string(), ...details })
  .refine((v) => v.kind === 'text' || v.ingredient !== null, { path: ['ingredient'], message: SUBSTANCE })
  .refine((v) => v.kind === 'ingredient' || v.substanceText.trim() !== '', { path: ['substanceText'], message: SUBSTANCE });

export function NewAllergyDialog({ path, onSaved, onClose }: Props) {
  const { t } = useTranslation('patients');
  const language = usePreferences((s) => s.language);
  const branch = useBranchHeader();
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    newSchema,
    { kind: 'ingredient', ingredient: null, substanceText: '', severity: 'Unknown', source: 'PatientReported', reaction: '' },
    async ({ kind, ingredient, substanceText, ...rest }) => {
      const body = { ...rest, activeIngredientId: kind === 'ingredient' ? ingredient?.id : null, substanceText: kind === 'text' ? substanceText : null };
      await apiFetch(`${path}/allergies`, { method: 'POST', body, ...branch });
      await onSaved();
    },
    { activeIngredientId: 'ingredient' },
  );
  const kind = useWatch({ control: form.control, name: 'kind' });
  return (
    <FormDialog title={t('allergies.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <SelectField label={t('allergies.kind')} hint={t(`allergies.kindHints.${kind}`)} {...field('kind')}>
        <option value="ingredient">{t('allergies.kinds.ingredient')}</option>
        <option value="text">{t('allergies.kinds.text')}</option>
      </SelectField>
      {kind === 'ingredient' ? (
        <Controller
          control={form.control}
          name="ingredient"
          render={({ field: f }) => (
            <Combobox ref={f.ref} label={t('allergies.ingredient')} error={errorOf('ingredient')} value={f.value} onChange={f.onChange} {...referenceChoices('active-ingredients', language)} />
          )}
        />
      ) : (
        <TextField label={t('allergies.substance')} dir="auto" maxLength={200} {...field('substanceText')} />
      )}
      <DetailFields field={field} />
    </FormDialog>
  );
}

/** Another substance is another allergy, so only its details can be edited. */
export function AllergyDialog({ path, allergy: a, onReload, onSaved, onClose }: Props & { allergy: Allergy; onReload: () => unknown }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const { field, onSubmit, failure, busy } = useApiForm(z.object(details), { severity: a.severity, source: a.source, reaction: asText(a.reaction) }, async (body) => {
    await apiFetch(`${path}/allergies/${a.id}`, { method: 'PUT', body, ifMatch: a.eTag, ...branch });
    await onSaved();
  });
  return (
    <FormDialog title={t('allergies.edit')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <DetailFields field={field} />
    </FormDialog>
  );
}

function DetailFields({ field }: { field: (name: keyof typeof details) => UseFormRegisterReturn & { error?: string } }) {
  const { t } = useTranslation('patients');
  return (
    <>
      <SelectField label={t('allergies.severity')} {...field('severity')}>
        {SEVERITIES.map((s) => (
          <option key={s} value={s}>
            {t(`allergies.severities.${s}`)}
          </option>
        ))}
      </SelectField>
      <SelectField label={t('allergies.source')} {...field('source')}>
        {SOURCES.map((s) => (
          <option key={s} value={s}>
            {t(`allergies.sources.${s}`)}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('allergies.reaction')} maxLength={500} {...field('reaction')} />
    </>
  );
}

const statusSchema = z.object({ status: z.enum(ALLERGY_STATUSES), reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code) });

/** Allergies are never deleted: one that no longer applies or was a mistake gets another status. */
export function AllergyStatusDialog({ path, allergy: a, onSaved, onClose }: Props & { allergy: Allergy }) {
  const { t } = useTranslation('patients');
  const branch = useBranchHeader();
  const others = ALLERGY_STATUSES.filter((s) => s !== a.status);
  const { field, onSubmit, failure, busy } = useApiForm(statusSchema, { status: others[0], reason: '' }, async (body) => {
    await apiFetch(`${path}/allergies/${a.id}/status`, { method: 'POST', body, ...branch });
    await onSaved();
  });
  return (
    <FormDialog title={t('allergies.changeStatus')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <SelectField label={t('allergies.newStatus')} {...field('status')}>
        {others.map((s) => (
          <option key={s} value={s}>
            {t(`allergies.statuses.${s}`)}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('common:reason')} maxLength={REASON.max} {...field('reason')} />
    </FormDialog>
  );
}
