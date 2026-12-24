import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Button } from '../../ui/Button';
import { TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { returnsKey, returnsPath } from './returns';

const schema = z.object({ note: z.string().trim().max(250, 'COMMON.TOO_LONG') });

export interface Inspection {
  returnId: string;
  lineId: string;
  name: string;
  disposition: 'Restocked' | 'Discarded';
}

/** Decides once whether a returned item goes back on the shelf or is lost (US-06-24). */
export function InspectDialog({ branchId, inspection: i, onClose }: { branchId: string; inspection: Inspection; onClose: () => void }) {
  const { t } = useTranslation('returns');
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  const refresh = () => queries.invalidateQueries({ queryKey: returnsKey(branchId) });
  const { field, onSubmit, failure, busy } = useApiForm(schema, { note: '' }, async ({ note }) => {
    const body = { disposition: i.disposition, note: note || null };
    try {
      await apiFetch(`${returnsPath(branchId)}/${i.returnId}/lines/${i.lineId}/disposition`, { method: 'POST', body, idempotencyKey: keyFor([i.lineId, body]) });
    } finally {
      await refresh(); // also when somebody else was faster
    }
    onClose();
  });
  return (
    <FormDialog title={t(`inspect.${i.disposition}`)} submitLabel={t(`inspect.${i.disposition}`)} danger={i.disposition === 'Discarded'} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose}>
      <p>
        <bdi className="font-semibold">{i.name}</bdi>
      </p>
      <p>{t(`inspect.help.${i.disposition}`)}</p>
      <TextAreaField label={t('inspect.note')} maxLength={250} {...field('note')} />
    </FormDialog>
  );
}

export function InspectButtons({ returnId, lineId, name, onOpen }: { returnId: string; lineId: string; name: string; onOpen: (inspection: Inspection) => void }) {
  const { t } = useTranslation('returns');
  return (
    <div className="flex flex-wrap gap-2">
      {(['Restocked', 'Discarded'] as const).map((disposition) => (
        <Button key={disposition} variant="quiet" aria-label={t(`inspect.${disposition}Of`, { name })} onClick={() => onOpen({ returnId, lineId, name, disposition })}>
          {t(`inspect.${disposition}`)}
        </Button>
      ))}
    </div>
  );
}
