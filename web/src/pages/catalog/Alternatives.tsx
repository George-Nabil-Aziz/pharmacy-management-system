import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Controller } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, withQuery } from '../../api/client';
import { orNull } from '../../lib/fields';
import { formatMoney } from '../../lib/format';
import { localized } from '../../lib/localName';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { ActiveBadge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { Combobox } from '../../ui/Combobox';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable, type Column } from '../../ui/DataTable';
import { CheckboxField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { MedicineName } from '../../ui/MedicineName';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { MEDICINES, type MedicineListItem } from './catalog';
import { useMedicineChoices } from './useMedicineChoices';

interface Alternative {
  medicine: MedicineListItem;
  note: string | null;
  /** The other medicine has this one as an alternative too. */
  isMutual: boolean;
}

/** Alternatives linked by hand, and suggestions with the same composition (US-03-13). Information for the pharmacist, no claim. */
export function Alternatives({ medicineId, active, canUpdate }: { medicineId: string; active: boolean; canUpdate: boolean }) {
  const { t } = useTranslation('catalog');
  const names = useMedicineNames();
  const path = `/catalog/medicines/${medicineId}`;
  const [linking, setLinking] = useState<{ medicine?: MedicineListItem } | null>(null);
  const [removing, setRemoving] = useState<Alternative | null>(null);
  const [suggesting, setSuggesting] = useState(false);
  const key = [...MEDICINES, 'alternatives', medicineId];
  const linked = useQuery({ queryKey: key, queryFn: async () => (await apiFetch<{ items: Alternative[] }>(`${path}/alternatives`)).items.map((a) => ({ ...a, id: a.medicine.id })), staleTime: 0 });
  const suggested = useQuery({ queryKey: [...key, 'suggestions'], queryFn: async () => (await apiFetch<{ items: MedicineListItem[] }>(`${path}/alternative-suggestions`)).items, enabled: suggesting, staleTime: 0 });
  const changed = () => Promise.all([linked.refetch(), suggesting ? suggested.refetch() : null]);
  const columns = useMedicineColumns();
  return (
    <Section
      title={t('alternatives.title')}
      actions={
        <>
          {!suggesting && (
            <Button variant="secondary" onClick={() => setSuggesting(true)}>
              {t('alternatives.suggest')}
            </Button>
          )}
          {canUpdate && active && (
            <Button variant="secondary" onClick={() => setLinking({})}>
              {t('alternatives.add')}
            </Button>
          )}
        </>
      }
    >
      <p className="mb-3 text-muted">{t('alternatives.help')}</p>
      <QueryView query={linked}>
        {(items) => (
          <DataTable
            caption={t('alternatives.title')}
            rows={items}
            empty={t('alternatives.empty')}
            columns={[
              ...columns<(typeof items)[number]>((a) => a.medicine),
              { header: t('alternatives.note'), cell: (a) => <bdi>{a.note}</bdi> },
              { header: t('common:status'), cell: (a) => <ActiveBadge active={a.medicine.status === 'Active'} /> },
              ...(canUpdate
                ? [
                    {
                      header: t('common:actions'),
                      cell: (a: (typeof items)[number]) => (
                        <Button variant="quiet" aria-label={t('alternatives.removeOf', { name: names(a.medicine).primary })} onClick={() => setRemoving(a)}>
                          {t('alternatives.remove')}
                        </Button>
                      ),
                    },
                  ]
                : []),
            ]}
          />
        )}
      </QueryView>
      {suggesting && (
        <div className="mt-6">
          <h3 className="font-semibold">{t('alternatives.suggestions')}</h3>
          <p className="mb-3 text-muted">{t('alternatives.suggestionsHelp')}</p>
          <QueryView query={suggested}>
            {(items) => (
              <DataTable
                caption={t('alternatives.suggestions')}
                rows={items}
                empty={t('alternatives.noSuggestions')}
                columns={[
                  ...columns<MedicineListItem>((m) => m),
                  ...(canUpdate && active
                    ? [
                        {
                          header: t('common:actions'),
                          cell: (m: MedicineListItem) => (
                            <Button variant="quiet" aria-label={t('alternatives.linkOf', { name: names(m).primary })} onClick={() => setLinking({ medicine: m })}>
                              {t('alternatives.link')}
                            </Button>
                          ),
                        },
                      ]
                    : []),
                ]}
              />
            )}
          </QueryView>
        </div>
      )}
      {linking && <LinkDialog path={path} medicine={linking.medicine} onSaved={changed} onClose={() => setLinking(null)} />}
      {removing && (
        <ConfirmDialog
          title={t('alternatives.remove')}
          confirmLabel={t('alternatives.remove')}
          danger
          onClose={() => setRemoving(null)}
          onConfirm={async () => {
            await apiFetch(withQuery(`${path}/alternatives/${removing.medicine.id}`, { bidirectional: 'true' }), { method: 'DELETE' });
            await changed();
          }}
        >
          <p>
            <bdi>{names(removing.medicine).primary}</bdi>
          </p>
          <p>{t(removing.isMutual ? 'alternatives.removeBoth' : 'alternatives.removeOne')}</p>
        </ConfirmDialog>
      )}
    </Section>
  );
}

function useMedicineColumns() {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  return <T,>(of: (row: T) => MedicineListItem): Column<T>[] => [
    { header: t('alternatives.medicine'), cell: (row) => <MedicineName medicine={of(row)} to={`/catalog/medicines/${of(row).id}`} /> },
    { header: t('dosageForm'), cell: (row) => [of(row).strengthText, localized(of(row).dosageForm, format.language)].filter(Boolean).join(' · ') },
    { header: t('manufacturer'), cell: (row) => <bdi>{of(row).manufacturer ? localized(of(row).manufacturer!, format.language) : null}</bdi> },
    { header: t('packPrice'), numeric: true, cell: (row) => <bdi>{formatMoney(of(row).price.packPrice, format, 4)}</bdi> },
  ];
}

const schema = z.object({ alternative: z.object({ id: z.string(), label: z.string() }).nullable().refine((v) => v !== null, 'COMMON.REQUIRED'), bidirectional: z.boolean(), note: z.string() });

/** Links the chosen medicine, or lets the user look for one. */
function LinkDialog({ path, medicine, onSaved, onClose }: { path: string; medicine?: MedicineListItem; onSaved: () => Promise<unknown>; onClose: () => void }) {
  const { t } = useTranslation('catalog');
  const names = useMedicineNames();
  const choices = useMedicineChoices();
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    schema,
    { alternative: medicine ? { id: medicine.id, label: names(medicine).primary } : null, bidirectional: true, note: '' },
    async ({ alternative, bidirectional, note }) => {
      await apiFetch(`${path}/alternatives`, { method: 'POST', body: { alternativeMedicineId: alternative!.id, bidirectional, note: orNull(note) } });
      await onSaved();
      onClose();
    },
    { alternativeMedicineId: 'alternative' },
  );
  return (
    <FormDialog title={t('alternatives.add')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <p>{t('alternatives.help')}</p>
      <Controller
        control={form.control}
        name="alternative"
        render={({ field: f }) => <Combobox ref={f.ref} label={t('alternatives.medicine')} error={errorOf('alternative')} value={f.value} onChange={f.onChange} {...choices} />}
      />
      <CheckboxField label={t('alternatives.both')} {...form.register('bidirectional')} />
      <TextField label={t('alternatives.note')} dir="auto" maxLength={200} {...field('note')} />
    </FormDialog>
  );
}
