import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { requiredText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { DataTable } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { Section } from '../../ui/Section';
import { BarcodeConflict } from './BarcodeConflict';
import type { Barcode } from './catalog';
import type { MedicineEditing } from './MedicinePage';

/** Barcodes of a medicine; the primary one is printed and shown in lists (US-03-06, US-03-17). */
export function Barcodes({ medicine: { data }, onReload, canUpdate }: MedicineEditing & { canUpdate: boolean }) {
  const { t } = useTranslation('catalog');
  const path = `/catalog/medicines/${data.id}/barcodes`;
  const [adding, setAdding] = useState(false);
  const [generating, setGenerating] = useState(false);
  const [changing, setChanging] = useState<{ barcode: Barcode; action: 'makePrimary' | 'removeBarcode' } | null>(null);
  const actions = {
    header: t('common:actions'),
    cell: (barcode: Barcode) => (
      <div className="flex flex-wrap gap-2">
        {!barcode.isPrimary && (
          <Button variant="quiet" aria-label={t('makePrimaryOf', { code: barcode.code })} onClick={() => setChanging({ barcode, action: 'makePrimary' })}>
            {t('makePrimary')}
          </Button>
        )}
        <Button variant="quiet" aria-label={t('removeBarcodeOf', { code: barcode.code })} onClick={() => setChanging({ barcode, action: 'removeBarcode' })}>
          {t('removeBarcode')}
        </Button>
      </div>
    ),
  };
  return (
    <Section
      title={t('barcodes')}
      actions={
        canUpdate && (
          <>
            <Button variant="secondary" onClick={() => setGenerating(true)}>
              {t('generateBarcode')}
            </Button>
            <Button variant="secondary" onClick={() => setAdding(true)}>
              {t('addBarcode')}
            </Button>
          </>
        )
      }
    >
      <DataTable
        caption={t('barcodes')}
        rows={data.barcodes}
        empty={t('noBarcodes')}
        columns={[
          { header: t('barcode'), cell: (b) => <bdi dir="ltr">{b.code}</bdi> },
          { header: t('barcodeFormat'), cell: (b) => t(`formats.${b.format}`) },
          { header: t('primary'), cell: (b) => b.isPrimary && <Badge tone="good">{t('primary')}</Badge> },
          ...(canUpdate ? [actions] : []),
        ]}
      />
      {adding && <BarcodeDialog path={path} onClose={() => setAdding(false)} onAdded={onReload} />}
      {generating && (
        <ConfirmDialog
          title={t('generateBarcode')}
          confirmLabel={t('generateBarcode')}
          onClose={() => setGenerating(false)}
          onConfirm={async () => {
            await apiFetch(`${path}/generate`, { method: 'POST' });
            await onReload();
          }}
        >
          <p>{t('generateBarcodeHelp')}</p>
        </ConfirmDialog>
      )}
      {changing && (
        <ConfirmDialog
          title={t(changing.action)}
          confirmLabel={t(changing.action)}
          danger={changing.action === 'removeBarcode'}
          onClose={() => setChanging(null)}
          onConfirm={async () => {
            await (changing.action === 'makePrimary' ? apiFetch(`${path}/${changing.barcode.id}/primary`, { method: 'PUT' }) : apiFetch(`${path}/${changing.barcode.id}`, { method: 'DELETE' }));
            await onReload();
          }}
        >
          <p>
            {t(`${changing.action}Help`)} <bdi dir="ltr">{changing.barcode.code}</bdi>
          </p>
        </ConfirmDialog>
      )}
    </Section>
  );
}

function BarcodeDialog({ path, onAdded, onClose }: { path: string; onAdded: () => Promise<void>; onClose: () => void }) {
  const { t } = useTranslation('catalog');
  const { field, onSubmit, failure, busy } = useApiForm(z.object({ code: requiredText, format: z.enum(['Gtin', 'Internal']) }), { code: '', format: 'Gtin' }, async (body) => {
    await apiFetch(path, { method: 'POST', body });
    await onAdded();
    onClose();
  });
  return (
    <FormDialog title={t('addBarcode')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <BarcodeConflict error={failure} />
      <TextField label={t('barcode')} hint={t('barcodeHint')} dir="ltr" maxLength={32} {...field('code')} />
      <SelectField label={t('barcodeFormat')} {...field('format')}>
        <option value="Gtin">{t('formats.Gtin')}</option>
        <option value="Internal">{t('formats.Internal')}</option>
      </SelectField>
    </FormDialog>
  );
}
