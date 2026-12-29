import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCan } from '../../auth/session';
import { formatNumber } from '../../lib/format';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { Section } from '../../ui/Section';
import { ItemDialog, RemoveItemDialog } from './EditDialogs';
import { ItemDose, ItemMedicine, ItemQuantity } from './ItemDetails';
import { MAX_ITEMS } from './prescriptionForm';
import { canDispense, type Prescription, type PrescriptionItem } from './prescriptions';
import { ActiveSubstitution, SubstituteDialog } from './SubstituteDialog';
import { useItemName } from './useItemName';

interface Props {
  path: string;
  record: Versioned<Prescription>;
  /** Changes when the user reloaded the record in a dialog, which then starts again. */
  version: number;
  editable: boolean;
  onChanged: () => Promise<unknown>;
  onReload: () => unknown;
}

/** The items of a prescription and how much of them was dispensed (US-08-04). */
export function Items({ path, record, version, editable, onChanged, onReload }: Props) {
  const { t } = useTranslation('prescriptions');
  const format = useFormatSettings();
  const name = useItemName();
  const [open, setOpen] = useState<{ action: 'edit' | 'remove' | 'substitute'; id: string } | 'new' | null>(null);
  const { items, removedItems, status } = record.data;
  const [substitutes, canVerify] = [useOrganizationSetting('AllowGenericSubstitution', false), useCan('prescriptions.prescriptions.verify')];
  const mayReplace = substitutes && canVerify && canDispense(status);
  const chosen = open && open !== 'new' ? items.find((i) => i.id === open.id) : undefined;
  const dialog = {
    path,
    record,
    onReload,
    onClose: () => setOpen(null),
    onSaved: async () => {
      setOpen(null);
      await onChanged();
    },
  };
  return (
    <Section
      title={t('items')}
      actions={
        editable && (
          <Button variant="secondary" disabled={items.length >= MAX_ITEMS} onClick={() => setOpen('new')}>
            {t('item.add')}
          </Button>
        )
      }
    >
      <DataTable
        caption={t('items')}
        rows={items}
        empty={t('noItems')}
        columns={[
          {
            header: t('item.medicineColumn'),
            cell: (i) => (
              <>
                <ItemMedicine item={i} />
                <ActiveSubstitution item={i} />
              </>
            ),
          },
          { header: t('item.dose'), cell: (i) => <ItemDose item={i} /> },
          { header: t('item.prescribed'), cell: (i) => <ItemQuantity item={i} /> },
          { header: t('item.dispensed'), numeric: true, cell: (i) => formatNumber(i.dispensedQuantityBaseUnits, format) },
          { header: t('item.remaining'), numeric: true, cell: (i) => (i.remainingQuantityBaseUnits === null ? '—' : formatNumber(i.remainingQuantityBaseUnits, format)) },
          ...(mayReplace
            ? [
                {
                  header: t('substitution.title'),
                  cell: (i: PrescriptionItem) =>
                    i.availableQuantityBaseUnits !== 0 && (
                      <Button variant="quiet" aria-label={t('substitution.recordOf', { name: name(i) })} onClick={() => setOpen({ action: 'substitute', id: i.id })}>
                        {t('substitution.record')}
                      </Button>
                    ),
                },
              ]
            : []),
          ...(editable
            ? [
                {
                  header: t('common:actions'),
                  cell: (i: PrescriptionItem) => (
                    <div className="flex flex-wrap gap-2">
                      <Button variant="quiet" aria-label={t('item.editOf', { name: name(i) })} onClick={() => setOpen({ action: 'edit', id: i.id })}>
                        {t('common:edit')}
                      </Button>
                      <Button variant="quiet" aria-label={t('item.removeOf', { name: name(i) })} onClick={() => setOpen({ action: 'remove', id: i.id })}>
                        {t('item.remove')}
                      </Button>
                    </div>
                  ),
                },
              ]
            : []),
        ]}
      />
      {removedItems.length > 0 && (
        <details className="mt-3">
          <summary className="w-fit cursor-pointer rounded-md px-1 text-accent">{t('removedItems')}</summary>
          <ul className="mt-2 list-disc space-y-1 ps-6 text-muted">
            {removedItems.map((i) => (
              <li key={i.id}>
                <bdi>{name(i)}</bdi>
              </li>
            ))}
          </ul>
        </details>
      )}
      {(open === 'new' || (open?.action === 'edit' && chosen)) && <ItemDialog key={version} {...dialog} item={chosen} />}
      {open !== 'new' && open?.action === 'substitute' && chosen && <SubstituteDialog key={version} {...dialog} item={chosen} />}
      {open !== 'new' && open?.action === 'remove' && chosen && <RemoveItemDialog {...dialog} item={chosen} />}
    </Section>
  );
}
