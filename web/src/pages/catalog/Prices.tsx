import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatMoney } from '../../lib/format';
import { useFormatSettings, useOrganizationSetting } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import type { Price } from './catalog';
import { REASON } from './medicineForm';
import type { MedicineEditing } from './MedicinePage';
import { PriceDialog } from './PriceDialog';

/** The price of the organization and the prices some branches have instead (US-03-07, US-03-08). */
export function Prices(edit: MedicineEditing) {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  const me = useSession((s) => s.me!);
  const canUpdate = useCan('catalog.prices.update');
  const overridesAllowed = useOrganizationSetting('AllowBranchPriceOverride', true);
  /** Whose price is being changed or removed: a branch, or `organization`. */
  const [changing, setChanging] = useState<string | null>(null);
  const [removing, setRemoving] = useState<string | null>(null);
  const m = edit.medicine.data;
  const money = (value: number) => <bdi>{formatMoney(value, format, 4)}</bdi>;
  const facts = (price: Price) => [
    { label: t('packPrice'), value: money(price.packPrice) },
    ...(m.allowSplitPack ? [{ label: t('unitPrice'), value: price.effectiveBaseUnitPrice === null ? t('common:none') : money(price.effectiveBaseUnitPrice) }] : []),
  ];

  const branches = me.branches.map((b) => ({ id: b.id, name: b.name, own: m.branchPrices.find((p) => p.branchId === b.id) }));
  const showBranches = overridesAllowed || branches.some((b) => b.own);
  const mayChangeBranches = canUpdate && overridesAllowed;

  return (
    <>
      <Section
        title={t('prices')}
        actions={
          // Only users of all branches change the price of the organization (US-03-07).
          canUpdate &&
          me.allBranches && (
            <Button variant="secondary" onClick={() => setChanging('organization')}>
              {t('changePrice')}
            </Button>
          )
        }
      >
        <Facts items={[...facts(m.price), ...(m.lastPurchaseCost === undefined ? [] : [{ label: t('lastPurchaseCost'), value: money(m.lastPurchaseCost) }])]} />
      </Section>
      {showBranches && (
        <Section title={t('branchPrices')}>
          {!overridesAllowed && <p className="mb-3 text-muted">{t('overridesOff')}</p>}
          <DataTable
            caption={t('branchPrices')}
            rows={branches}
            empty={t('common:none')}
            columns={[
              { header: t('branch'), cell: (b) => <bdi>{b.name}</bdi> },
              { header: t('packPrice'), numeric: true, cell: (b) => money((b.own ?? m.price).packPrice) },
              { header: t('source'), cell: (b) => t(b.own ? 'ownPrice' : 'organizationPrice') },
              ...(mayChangeBranches
                ? [
                    {
                      header: t('common:actions'),
                      cell: (b: (typeof branches)[number]) => (
                        <div className="flex flex-wrap gap-2">
                          <Button variant="quiet" aria-label={t('setBranchPriceOf', { name: b.name })} onClick={() => setChanging(b.id)}>
                            {t('setBranchPrice')}
                          </Button>
                          {b.own && (
                            <Button variant="quiet" aria-label={t('removeBranchPriceOf', { name: b.name })} onClick={() => setRemoving(b.id)}>
                              {t('removeBranchPrice')}
                            </Button>
                          )}
                        </div>
                      ),
                    },
                  ]
                : []),
            ]}
          />
        </Section>
      )}
      {changing && (
        <PriceDialog
          key={edit.version}
          {...edit}
          branch={branches.find((b) => b.id === changing)}
          onClose={() => setChanging(null)}
          onSaved={(record) => {
            setChanging(null);
            edit.onSaved(record);
          }}
        />
      )}
      {removing && (
        <ReasonDialog
          title={t('removeBranchPrice')}
          rule={REASON}
          onClose={() => setRemoving(null)}
          onSubmit={async (reason) => {
            await apiFetch(`/branches/${removing}/catalog/medicines/${m.id}/price`, { method: 'DELETE', body: { reason } });
            await edit.onReload();
            setRemoving(null);
          }}
        >
          <p>{t('removeBranchPriceHelp')}</p>
        </ReasonDialog>
      )}
    </>
  );
}
