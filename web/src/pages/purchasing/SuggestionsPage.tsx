import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { ApiError, apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatMoney, formatNumber, toWesternDigits } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { DataTable, type Column } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { control } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useErrorText } from '../../ui/useErrorText';
import { ordersKey, ordersPage } from '../purchase-orders/orders';
import { supplierChoices } from '../suppliers/suppliers';
import { purchasingKey, type CreatedOrder, type Suggestion } from './purchasing';

/** What will be ordered of one medicine, as typed. */
interface Wish {
  chosen: boolean;
  packs: string;
  cost: string;
  supplier: Choice | null;
}

type Row = Suggestion & { id: string; name: string; wish: Wish };

/** Medicines at or below their minimum, and one draft order for each supplier of those that are chosen (US-05-22). */
export function SuggestionsPage() {
  const { t } = useTranslation('purchasing');
  const { branchId } = useParams() as { branchId: string };
  const suggestions = useQuery({ queryKey: [...purchasingKey(branchId), 'suggestions'], queryFn: () => apiFetch<{ items: Suggestion[] }>(`/branches/${branchId}/purchase-suggestions`), staleTime: 0 });
  return (
    <>
      <PageHeader title={t('suggestions.title')} description={t('suggestions.help')} />
      <QueryView query={suggestions}>{({ items }) => <Suggestions branchId={branchId} items={items} />}</QueryView>
    </>
  );
}

function Suggestions({ branchId, items }: { branchId: string; items: Suggestion[] }) {
  const { t } = useTranslation('purchasing');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const errorText = useErrorText();
  const queries = useQueryClient();
  const canCreate = useCan('procurement.purchase-orders.create');
  const keyFor = useIdempotencyKey();
  const [choosing, setChoosing] = useState<Row | null>(null);
  const [changes, setChanges] = useState<Record<string, Partial<Wish>>>({});

  const rows: Row[] = items.map((s) => {
    const supplier = s.supplier?.status === 'Active' ? { id: s.supplier.id, label: localName(s.supplier, format.language) } : null;
    // Somebody has already thought of a medicine that waits in another draft, so it is not chosen again by itself.
    const wish = { chosen: supplier !== null && s.waitingPacks === 0, packs: String(s.suggestedPacks), cost: s.lastUnitCostPerPack === undefined ? '' : String(s.lastUnitCostPerPack), supplier };
    return { ...s, id: s.medicine.id, name: names(s.medicine).primary, wish: { ...wish, ...changes[s.medicine.id] } };
  });
  const chosen = rows.filter((r) => r.wish.chosen);

  const create = useMutation({
    mutationFn: (lines: object[]) => apiFetch<{ items: CreatedOrder[] }>(`/branches/${branchId}/purchase-suggestions/create-orders`, { method: 'POST', body: { lines }, idempotencyKey: keyFor(lines) }),
    onSuccess: () => {
      setChanges({});
      void queries.invalidateQueries({ queryKey: ordersKey(branchId) });
    },
    // Also after a refusal: something may have been ordered in the meantime.
    onSettled: () => queries.invalidateQueries({ queryKey: purchasingKey(branchId) }),
  });
  const send = () =>
    create.mutate(
      chosen.map(({ id, wish }) => ({ medicineId: id, supplierId: wish.supplier?.id ?? null, orderedPacks: Number(toWesternDigits(wish.packs)) || 0, expectedUnitCostPerPack: toWesternDigits(wish.cost).trim() || null })),
    );
  const problems = Object.entries(create.error instanceof ApiError ? create.error.fieldErrors : {}).flatMap(([field, codes]) => {
    const line = /^lines\[(\d+)\]/.exec(field)?.[1];
    const id = line && (create.variables?.[Number(line)] as { medicineId: string } | undefined)?.medicineId;
    const name = rows.find((r) => r.id === id)?.name;
    return name ? codes.map((code) => ({ key: `${field}-${code}`, text: `${name}: ${errorText(code)}` })) : [];
  });

  const change = (id: string, wish: Partial<Wish>) => {
    create.reset();
    setChanges((now) => ({ ...now, [id]: { ...now[id], ...wish } }));
  };
  const input = (r: Row, field: 'packs' | 'cost', label: string, width: string) => (
    <div className={width}>
      <input aria-label={t(label, { name: r.name })} inputMode={field === 'packs' ? 'numeric' : 'decimal'} className={control} value={r.wish[field]} onChange={(e) => change(r.id, { [field]: e.target.value, chosen: true })} />
    </div>
  );
  const quantity = (value: number) => formatNumber(value, format);
  const packOf = (r: Row) => <span className="block text-sm text-muted">{t('suggestions.packSize', { size: quantity(r.medicine.packSize) })}</span>;
  const reading: Column<Row>[] = [
    {
      header: t('suggestions.packs'),
      numeric: true,
      cell: (r) => (
        <>
          {quantity(r.suggestedPacks)}
          {packOf(r)}
        </>
      ),
    },
  ];
  const supplier: Column<Row> = {
    header: t('supplier'),
    cell: (r) =>
      canCreate ? (
        <div className="min-w-36">
          {r.wish.supplier ? <bdi>{r.wish.supplier.label}</bdi> : <span className="text-warning">{t(r.supplier ? 'suggestions.supplierInactive' : 'suggestions.noSupplier', { name: r.supplier && localName(r.supplier, format.language) })}</span>}
          <Button variant="quiet" aria-label={t('suggestions.chooseSupplierOf', { name: r.name })} onClick={() => setChoosing(r)}>
            {t('suggestions.chooseSupplier')}
          </Button>
        </div>
      ) : r.supplier ? (
        <bdi>{localName(r.supplier, format.language)}</bdi>
      ) : (
        t('suggestions.noSupplier')
      ),
  };
  const writing: Column<Row>[] = [
    {
      header: t('suggestions.packs'),
      cell: (r) => (
        <>
          {input(r, 'packs', 'suggestions.packsOf', 'w-20')}
          {packOf(r)}
        </>
      ),
    },
    { header: t('suggestions.cost'), cell: (r) => input(r, 'cost', 'suggestions.costOf', 'w-28') },
  ];
  return (
    <div className="space-y-4">
      {create.data && (
        <Alert>
          <p>{t('suggestions.created', { count: create.data.items.length })}</p>
          <ul className="mt-1 list-inside list-disc">
            {create.data.items.map((o) => (
              <li key={o.id}>
                <Link to={`${ordersPage(branchId)}/${o.id}`} className="text-accent underline">
                  <bdi dir="ltr">{o.number}</bdi>
                </Link>{' '}
                <bdi>{localName(o.supplier, format.language)}</bdi> · <bdi>{formatMoney(o.totalAmount, format)}</bdi>
              </li>
            ))}
          </ul>
        </Alert>
      )}
      <DataTable
        caption={t('suggestions.title')}
        rows={rows}
        empty={t('suggestions.empty')}
        columns={[
          ...(canCreate
            ? [{ header: t('suggestions.order'), cell: (r: Row) => <input type="checkbox" className="size-5" aria-label={t('suggestions.orderOf', { name: r.name })} checked={r.wish.chosen} onChange={(e) => change(r.id, { chosen: e.target.checked })} /> }]
            : []),
          {
            header: t('medicine'),
            cell: (r) => (
              <>
                <MedicineName medicine={r.medicine} />
                <span className="mt-1 flex flex-wrap gap-1">
                  {r.lowSince && <Badge tone="warning">{t('suggestions.low')}</Badge>}
                  {r.waitingPacks > 0 && <Badge>{t('suggestions.waiting', { packs: quantity(r.waitingPacks) })}</Badge>}
                </span>
              </>
            ),
          },
          supplier,
          { header: t('suggestions.sellable'), numeric: true, cell: (r) => quantity(r.sellable) },
          { header: t('suggestions.onOrder'), numeric: true, cell: (r) => quantity(r.onOrder) },
          { header: t('suggestions.levels'), numeric: true, cell: (r) => <bdi dir="ltr">{`${quantity(r.minQuantity)} – ${quantity(r.maxQuantity)}`}</bdi> },
          ...(canCreate ? writing : reading),
        ]}
      />
      {problems.length > 0 ? (
        <Alert tone="danger">
          <ul>
            {problems.map((p) => (
              <li key={p.key}>{p.text}</li>
            ))}
          </ul>
        </Alert>
      ) : (
        <ErrorAlert error={create.error} />
      )}
      {canCreate && rows.length > 0 && (
        <div className="flex flex-wrap items-center gap-3">
          <Button busy={create.isPending} disabled={chosen.length === 0} onClick={send}>
            {t('suggestions.create')}
          </Button>
          <p className="text-muted">{t('suggestions.summary', { medicines: quantity(chosen.length), suppliers: quantity(new Set(chosen.flatMap((r) => r.wish.supplier?.id ?? [])).size) })}</p>
        </div>
      )}
      {choosing && (
        <Dialog title={t('suggestions.chooseSupplierOf', { name: choosing.name })} onClose={() => setChoosing(null)}>
          {/* room for the list of choices */}
          <div className="min-h-72">
            <Combobox
              label={t('supplier')}
              value={null}
              onChange={(supplier) => {
                if (!supplier) return;
                change(choosing.id, { supplier, chosen: true });
                setChoosing(null);
              }}
              {...supplierChoices(format.language)}
            />
          </div>
          <DialogActions>
            <Button variant="secondary" onClick={() => setChoosing(null)}>
              {t('common:close')}
            </Button>
          </DialogActions>
        </Dialog>
      )}
    </div>
  );
}
