import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, withQuery } from '../../api/client';
import { dayIn, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import type { Choice } from '../../ui/Combobox';
import type { Page } from '../../ui/DataTable';
import { CheckboxField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { batchName, inventoryPath, type Batch } from './documents';

interface Props {
  branchId: string;
  medicine: Choice;
  /** For a write-off of expired stock. */
  onlyExpired: boolean;
  /** Batches that already have a line. */
  taken: string[];
  onPick: (batch: Batch) => void;
  /** For stock whose batch is not in the system; missing where nothing can be added to stock. */
  onFound?: () => void;
  onClose: () => void;
}

/** The batches of the chosen medicine, to take one into the document. */
export function BatchPicker({ branchId, medicine, onlyExpired, taken, onPick, onFound, onClose }: Props) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  const [withEmpty, setWithEmpty] = useState(false);
  const area = useRef<HTMLDivElement>(null);
  const filter = { medicineId: medicine.id, onlyWithStock: withEmpty ? undefined : 'true', expiryTo: onlyExpired ? dayIn(format.timeZone) : undefined, pageSize: 100 };
  const batches = useQuery({ queryKey: [['branch', branchId], 'stock-documents', 'batches', filter], queryFn: () => apiFetch<Page<Batch>>(withQuery(`${inventoryPath(branchId)}/batches`, filter)), staleTime: 0, gcTime: 0 });
  const loaded = batches.data !== undefined;
  useEffect(() => {
    const [cancel, first] = area.current?.querySelectorAll('button') ?? [];
    if (loaded) (first ?? cancel)?.focus();
  }, [loaded]);
  return (
    <div ref={area} className="mt-4 rounded-md border border-line bg-surface p-4">
      <Section
        title={t('pick.title', { name: medicine.label })}
        actions={
          <Button variant="quiet" onClick={onClose}>
            {t('common:cancel')}
          </Button>
        }
      >
        <QueryView query={batches}>
          {({ items }) => (
            <>
              {items.length === 0 && <p className="text-muted">{t(onlyExpired ? 'pick.noneExpired' : 'pick.none')}</p>}
              <ul className="divide-y divide-line">
                {items.map((b) => (
                  <li key={b.id} className="flex flex-wrap items-center justify-between gap-3 py-2">
                    <span>
                      <bdi dir="ltr" className="font-medium">
                        {batchName(b)}
                      </bdi>{' '}
                      {(b.ineligibleReason === 'Expired' || b.ineligibleReason === 'Quarantined') && <Badge tone="danger">{t(`pick.${b.ineligibleReason}`)}</Badge>}
                      <span className="block text-sm text-muted">
                        {t('onHand', { units: formatNumber(b.onHand, format) })} {b.reserved > 0 && t('reserved', { units: formatNumber(b.reserved, format) })}
                      </span>
                    </span>
                    {taken.includes(b.id) ? (
                      <span className="text-sm text-muted">{t('pick.taken')}</span>
                    ) : (
                      <Button variant="secondary" aria-label={t('pick.addOf', { batch: batchName(b) })} onClick={() => onPick(b)}>
                        {t('pick.add')}
                      </Button>
                    )}
                  </li>
                ))}
              </ul>
            </>
          )}
        </QueryView>
        {onFound && (
          <div className="mt-4 flex flex-wrap items-center gap-4">
            <Button variant="secondary" onClick={onFound}>
              {t('pick.found')}
            </Button>
            <CheckboxField label={t('pick.withEmpty')} checked={withEmpty} onChange={(e) => setWithEmpty(e.target.checked)} />
          </div>
        )}
      </Section>
    </div>
  );
}
