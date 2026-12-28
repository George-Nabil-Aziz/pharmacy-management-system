import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { supplierChoices } from '../suppliers/suppliers';
import { BatchPriceDialog, MetadataDialog } from './BatchDialogs';
import { BatchState } from './BatchState';
import { Movements } from './Movements';
import { stockKey, stockPath, useStockCardLink, type Batch } from './stock';

/** One batch with its last movements, its correction and its own price (US-04-01, US-04-14). */
export function BatchPage() {
  const { t } = useTranslation('stock');
  const { branchId, batchId } = useParams() as { branchId: string; batchId: string };
  const path = `${stockPath(branchId)}/batches/${batchId}`;
  const { query, version, reload, saved } = useRecord<Batch>([...stockKey(branchId), 'batch', batchId], path);
  const canCorrect = useCan('inventory.batches.update-metadata');
  const canSetPrice = useCan('catalog.prices.update') && canCorrect;
  const [open, setOpen] = useState<'metadata' | 'price' | null>(null);
  const [isSaved, setIsSaved] = useState(false);
  const show = (dialog: 'metadata' | 'price') => {
    setIsSaved(false);
    setOpen(dialog);
  };
  const close = () => setOpen(null);
  return (
    <QueryView query={query}>
      {(batch) => {
        const b = batch.data;
        // Later the label is part of the history of sales; the server refuses the correction too (BR-04-017).
        const locked = (b.movements?.[0]?.batchSequence ?? 0) > 1;
        const dialog = {
          path,
          batch,
          onReload: reload,
          onClose: close,
          onSaved: (record: Versioned<Batch>) => {
            saved(record);
            close();
            setIsSaved(true);
          },
        };
        return (
          <>
            <PageHeader title={t('detail.title', { number: b.batchNumber })} description={<BatchState batch={b} />}>
              {canCorrect && !locked && (
                <Button variant="secondary" onClick={() => show('metadata')}>
                  {t('detail.correct')}
                </Button>
              )}
              {canSetPrice && (
                <Button variant="secondary" onClick={() => show('price')}>
                  {t('detail.setPrice')}
                </Button>
              )}
            </PageHeader>
            <div className="mb-4 space-y-3 empty:hidden">
              {isSaved && <Alert>{t('common:saved')}</Alert>}
              {canCorrect && locked && <p className="text-sm text-muted">{t('detail.locked')}</p>}
            </div>
            <BatchFacts branchId={branchId} batch={b} />
            <Section title={t('detail.movements')}>
              <Movements branchId={branchId} caption={t('detail.movements')} empty={t('card.empty')} rows={b.movements ?? []} withBatch={false} />
            </Section>
            {open === 'metadata' && <MetadataDialog key={version} {...dialog} />}
            {open === 'price' && <BatchPriceDialog key={version} {...dialog} />}
          </>
        );
      }}
    </QueryView>
  );
}

function BatchFacts({ branchId, batch: b }: { branchId: string; batch: Batch }) {
  const { t } = useTranslation('stock');
  const format = useFormatSettings();
  const linkOf = useStockCardLink(branchId);
  const suppliers = supplierChoices(format.language, '');
  const pathOf = useEntityPath();
  const supplierPath = pathOf(b.supplierId ? { type: 'Supplier', id: b.supplierId } : null);
  const supplier = useQuery({ queryKey: [...suppliers.queryKey, 'name', b.supplierId], queryFn: () => suppliers.load(b.supplierId!), enabled: supplierPath !== null });
  return (
    <div className="mb-8">
      <Facts
        items={[
          { label: t('medicine'), value: <MedicineName medicine={b.medicine} to={linkOf(b.medicine.id)} /> },
          { label: t('expiryDate'), value: <bdi>{formatDate(b.expiryDate, format)}</bdi> },
          { label: t('detail.createdAt'), value: <bdi>{formatDateTime(b.createdAt, format)}</bdi> },
          { label: t('onHand'), value: formatNumber(b.onHand, format) },
          {
            label: t('reserved'),
            value: (
              <>
                {formatNumber(b.reserved, format)}
                {b.reservations?.map((r) => {
                  const path = pathOf({ type: r.documentType, id: r.documentId }, branchId);
                  const text = t('detail.heldBy', { document: t(`documents.${r.documentType}`), units: formatNumber(r.quantity, format) });
                  return (
                    <span key={r.documentId} className="block text-sm">
                      {path ? (
                        <Link to={path} className="text-accent underline">
                          {text}
                        </Link>
                      ) : (
                        text
                      )}
                    </span>
                  );
                })}
              </>
            ),
          },
          { label: t('sellable'), value: formatNumber(b.sellable, format) },
          { label: t('packSize'), value: formatNumber(b.medicine.packSize, format) },
          { label: t('detail.ownPrice'), value: b.sellingPriceOverride === null ? t('detail.noOwnPrice') : <bdi>{formatMoney(b.sellingPriceOverride, format, 4)}</bdi> },
          ...(supplierPath
            ? [
                {
                  label: t('supplier'),
                  value: (
                    <Link to={supplierPath} className="text-accent underline">
                      <bdi>{supplier.data ?? t('supplier')}</bdi>
                    </Link>
                  ),
                },
              ]
            : []),
          ...(b.quarantineReason ? [{ label: t('detail.quarantineReason'), value: <bdi>{b.quarantineReason}</bdi> }] : []),
          ...(b.unitCost !== undefined ? [{ label: t('unitCost'), value: <bdi>{formatMoney(b.unitCost, format, 4)}</bdi> }] : []),
          ...(b.onHandValue !== undefined ? [{ label: t('value'), value: <bdi>{formatMoney(b.onHandValue, format)}</bdi> }] : []),
        ]}
      />
    </div>
  );
}
