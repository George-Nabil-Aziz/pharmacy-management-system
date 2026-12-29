import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { PosMedicine } from '../../stores/cart';
import { Button } from '../../ui/Button';
import { MedicineName } from '../../ui/MedicineName';
import { posKey, posPath, useStockText } from './pos';
import { ClassBadges } from './PosSearch';

/** The linked alternatives of a medicine that is out of stock (US-06-01-AC5). They are shown; the user decides. */
export function Alternatives({ branchId, medicineId, onPick }: { branchId: string; medicineId: string; onPick: (medicine: PosMedicine) => void }) {
  const { t } = useTranslation('pos');
  const format = useFormatSettings();
  const nameOf = useMedicineNames();
  const stockText = useStockText();
  const found = useQuery({
    queryKey: [...posKey(branchId), 'alternatives', medicineId],
    queryFn: async () => (await apiFetch<{ items: PosMedicine[] }>(`${posPath(branchId)}/medicines/${medicineId}/alternatives`)).items,
    staleTime: 0, // stock changes with every sale
  });
  if (!found.data || found.data.length === 0) return null;
  return (
    <div className="mt-3 text-ink">
      <p className="font-semibold">{t('alternatives.title')}</p>
      <p className="text-sm">{t('alternatives.help')}</p>
      <ul className="mt-2 divide-y divide-line rounded-md border border-line bg-surface">
        {found.data.map((m) => (
          <li key={m.id} className="flex flex-wrap items-center justify-between gap-3 p-3">
            <div>
              <MedicineName medicine={m} />
              <p className="flex flex-wrap items-center gap-2 text-sm text-muted">
                {m.strengthText && <bdi dir="ltr">{m.strengthText}</bdi>}
                <bdi>{formatMoney(m.packPrice, format, 4)}</bdi>
                <span>{stockText(m)}</span>
                <ClassBadges medicine={m} />
              </p>
            </div>
            <Button variant="secondary" aria-label={t('alternatives.addOf', { name: nameOf(m).primary })} onClick={() => onPick(m)}>
              {t('alternatives.add')}
            </Button>
          </li>
        ))}
      </ul>
    </div>
  );
}
