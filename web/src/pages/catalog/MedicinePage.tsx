import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams } from 'react-router';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { useActiveBranch, useCan } from '../../auth/session';
import { formatDateTime, formatNumber } from '../../lib/format';
import { localized } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { useRecord, type Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { ActiveBadge } from '../../ui/Badge';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts, Section } from '../../ui/Section';
import { Alternatives } from './Alternatives';
import { Barcodes } from './Barcodes';
import { categoryPaths, MEDICINES, useCategories, type Medicine } from './catalog';
import { ClassificationDialog, CompositionDialog, DeactivateMedicineDialog } from './MedicineDialogs';
import { PriceHistory } from './PriceHistory';
import { Prices } from './Prices';

/** One medicine with everything that belongs to it (US-03-12). */
export function MedicinePage() {
  const { medicineId } = useParams() as { medicineId: string };
  const { query, version, reload, saved } = useRecord<Medicine>([...MEDICINES, 'detail', medicineId], `/catalog/medicines/${medicineId}`);
  return <QueryView query={query}>{(medicine) => <MedicineView key={medicineId} medicine={medicine} version={version} onReload={reload} onSaved={saved} />}</QueryView>;
}

/** What every part of the page gets to change the medicine: it has one ETag for all of it. */
export interface MedicineEditing {
  medicine: Versioned<Medicine>;
  /** Changes when the forms should start again from the newest values. */
  version: number;
  onReload: () => Promise<void>;
  onSaved: (medicine: Versioned<Medicine>) => void;
}

type Open = 'composition' | 'classification' | 'deactivate' | 'reactivate' | 'delete';

function MedicineView({ medicine, version, onReload, onSaved }: MedicineEditing) {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  const navigate = useNavigate();
  const queries = useQueryClient();
  const m = medicine.data;
  const { primary, secondary } = useMedicineNames()(medicine.data);
  const paths = categoryPaths(useCategories().data ?? [], format.language);
  const [canUpdate, canClassify, canDeactivate] = [useCan('catalog.medicines.update'), useCan('catalog.medicines.classify'), useCan('catalog.medicines.deactivate')];
  const branch = useActiveBranch();
  const canSeeMovements = useCan('inventory.movements.read');
  const canCompare = useCan('procurement.purchase-orders.read') && m.lastPurchaseCost !== undefined;
  const [open, setOpen] = useState<Open | null>(null);
  const [message, setMessage] = useState(useHistoryMessage());

  const active = m.status === 'Active';
  const path = `/catalog/medicines/${m.id}`;
  const text = (value: string | null) => (value ? <bdi className="whitespace-pre-wrap">{value}</bdi> : t('common:none'));
  const close = () => setOpen(null);
  const refreshOthers = () => {
    void queries.invalidateQueries({ queryKey: [...MEDICINES, 'list'] });
    void queries.invalidateQueries({ queryKey: [...MEDICINES, 'search'] });
    void queries.invalidateQueries({ queryKey: [...MEDICINES, 'price-history', m.id] });
  };
  const edit = {
    medicine,
    version,
    onReload: async () => {
      await onReload();
      refreshOthers();
    },
    onSaved: (record: Versioned<Medicine>) => {
      onSaved(record);
      close();
      setMessage('saved');
      refreshOthers();
    },
  };
  const button = (action: Open, label: string, danger = false) => (
    <Button variant={danger ? 'danger' : 'secondary'} onClick={() => setOpen(action)}>
      {t(label)}
    </Button>
  );

  return (
    <>
      <PageHeader
        title={primary}
        description={
          <div className="space-y-2">
            {secondary && (
              <p>
                <bdi>{secondary}</bdi>
              </p>
            )}
            <ActiveBadge active={active} />
          </div>
        }
      >
        {canSeeMovements && branch && (
          <ButtonLink to={`/b/${branch.id}/stock/medicines/${m.id}`} variant="secondary">
            {t('stockCard')}
          </ButtonLink>
        )}
        {canCompare && branch && (
          <ButtonLink to={`/b/${branch.id}/procurement/supplier-prices?medicineId=${m.id}`} variant="secondary">
            {t('supplierPrices')}
          </ButtonLink>
        )}
        {active && branch && (
          <ButtonLink to={`/b/${branch.id}/catalog/shelf-labels?medicine=${m.id}`} variant="secondary">
            {t('shelfLabel')}
          </ButtonLink>
        )}
        {canUpdate && (
          <ButtonLink to={`${path}/edit`} variant="secondary">
            {t('edit')}
          </ButtonLink>
        )}
        {canDeactivate && (active ? button('deactivate', 'common:deactivate', true) : button('reactivate', 'common:reactivate'))}
        {canDeactivate && button('delete', 'common:delete', true)}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        {message && <Alert>{t(`messages.${message}`)}</Alert>}
        {!active && (
          <Alert tone="warning">
            {t('inactiveSince', { date: m.deactivatedAt ? formatDateTime(m.deactivatedAt, format) : '' })} <bdi>{m.deactivationReason}</bdi>
          </Alert>
        )}
      </div>

      <Section title={t('sections.identity')}>
        <Facts
          items={[
            { label: t('code'), value: <bdi dir="ltr">{m.code}</bdi> },
            { label: t('genericName'), value: text(m.genericName) },
            { label: t('category'), value: paths.get(m.categoryId) ?? localized(m.category, format.language) },
            { label: t('dosageForm'), value: localized(m.dosageForm, format.language) },
            { label: t('manufacturer'), value: m.manufacturer ? localized(m.manufacturer, format.language) : t('common:none') },
            { label: t('taxCategory'), value: t('taxWithRate', { name: localized(m.taxCategory, format.language), rate: formatNumber(m.taxRatePercent, format) }) },
            { label: t('packSize'), value: t('packOf', { size: formatNumber(m.packSize, format), unit: localized({ en: m.baseUnitNameEn, ar: m.baseUnitNameAr }, format.language) }) },
            { label: t('packDescription'), value: text(m.packDescription) },
            { label: t('allowSplitPack'), value: t(m.allowSplitPack ? 'common:yes' : 'common:no') },
            { label: t('defaultMinStock'), value: m.defaultMinStock === null ? t('common:none') : formatNumber(m.defaultMinStock, format) },
          ]}
        />
      </Section>

      <Section title={t('class')} actions={canClassify && button('classification', 'changeClass')}>
        <p>{t(`classes.${m.prescriptionClass}`)}</p>
      </Section>

      <Section title={t('sections.composition')} actions={canUpdate && button('composition', 'changeComposition')}>
        {m.ingredients.length === 0 ? (
          <p className="text-muted">{t('noIngredients')}</p>
        ) : (
          <ul className="space-y-1 rounded-md border border-line bg-surface p-4">
            {m.ingredients.map((i) => (
              <li key={i.activeIngredientId}>
                <bdi>{localized({ en: i.nameEn, ar: i.nameAr }, format.language)}</bdi> <bdi dir="ltr">{`${formatNumber(i.strengthValue, format)} ${i.strengthUnit}`}</bdi>
              </li>
            ))}
          </ul>
        )}
      </Section>

      <Alternatives medicineId={m.id} active={active} canUpdate={canUpdate} />
      <Prices {...edit} />
      <Barcodes {...edit} canUpdate={canUpdate} />

      <Section title={t('sections.storage')}>
        <Facts
          items={[
            { label: t('storage'), value: t(`storages.${m.storageCondition}`) },
            { label: t('protectFromLight'), value: t(m.protectFromLight ? 'common:yes' : 'common:no') },
            { label: t('storageInstructions'), value: text(localized({ en: m.storageInstructionsEn ?? '', ar: m.storageInstructionsAr }, format.language)) },
            { label: t('description'), value: text(localized({ en: m.descriptionEn ?? '', ar: m.descriptionAr }, format.language)) },
          ]}
        />
      </Section>

      <PriceHistory medicineId={m.id} />

      {open === 'composition' && <CompositionDialog key={version} {...edit} onClose={close} />}
      {open === 'classification' && <ClassificationDialog key={version} {...edit} onClose={close} />}
      {open === 'deactivate' && <DeactivateMedicineDialog {...edit} onClose={close} />}
      {open === 'reactivate' && (
        <ConfirmDialog
          title={t('common:reactivate')}
          confirmLabel={t('common:reactivate')}
          onClose={close}
          onConfirm={async () => edit.onSaved(await apiFetchWithEtag<Medicine>(`${path}/reactivate`, { method: 'POST' }))}
        >
          <p>{t('reactivateHelp')}</p>
        </ConfirmDialog>
      )}
      {open === 'delete' && (
        <ConfirmDialog
          title={t('common:delete')}
          confirmLabel={t('common:delete')}
          danger
          onClose={close}
          onConfirm={async () => {
            await apiFetch(path, { method: 'DELETE' });
            refreshOthers();
            await navigate('/catalog/medicines');
          }}
        >
          <p>{t('deleteHelp')}</p>
        </ConfirmDialog>
      )}
    </>
  );
}
