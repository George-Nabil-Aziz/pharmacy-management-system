import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { localName } from '../../lib/localName';
import { usePreferences } from '../../stores/preferences';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';

export type Action = 'deactivate' | 'reactivate' | 'delete' | 'set-default';

interface Props {
  item: { id: string; nameEn: string; nameAr: string | null };
  /** Path of the list, such as `/catalog/manufacturers`. */
  path: string;
  /** What may be done with the entry besides editing it. */
  actions: Action[];
  onEdit: () => void;
  onChanged: () => Promise<unknown>;
}

/** The buttons of one entry of a reference list. */
export function ReferenceActions({ item, path, actions, onEdit, onChanged }: Props) {
  const { t } = useTranslation('catalog');
  const name = localName(item, usePreferences((s) => s.language));
  const [asking, setAsking] = useState<Action | null>(null);
  const label = (action: Action) => t(action === 'set-default' ? 'reference.setDefault' : `common:${action}`);
  return (
    <div className="flex flex-wrap gap-1">
      <Button variant="quiet" aria-label={t('reference.actionOf', { action: t('common:edit'), name })} onClick={onEdit}>
        {t('common:edit')}
      </Button>
      {actions.map((action) => (
        <Button key={action} variant="quiet" aria-label={t('reference.actionOf', { action: label(action), name })} onClick={() => setAsking(action)}>
          {label(action)}
        </Button>
      ))}
      {asking && (
        <ConfirmDialog
          title={label(asking)}
          confirmLabel={label(asking)}
          danger={asking === 'delete' || asking === 'deactivate'}
          onClose={() => setAsking(null)}
          onConfirm={async () => {
            await (asking === 'delete' ? apiFetch(`${path}/${item.id}`, { method: 'DELETE' }) : apiFetch(`${path}/${item.id}/${asking}`, { method: 'POST' }));
            await onChanged();
          }}
        >
          <p>
            <bdi className="font-semibold">{name}</bdi>
          </p>
          <p>{t(`reference.confirm.${asking}`)}</p>
        </ConfirmDialog>
      )}
    </div>
  );
}
