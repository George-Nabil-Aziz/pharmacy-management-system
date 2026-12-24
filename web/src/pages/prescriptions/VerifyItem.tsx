import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { Combobox, type Choice } from '../../ui/Combobox';
import { useMedicineChoices } from '../catalog/useMedicineChoices';
import { Check } from './Check';
import { ItemDose, ItemMedicine, ItemQuantity } from './ItemDetails';
import type { PrescriptionItem } from './prescriptions';
import { useItemName } from './useItemName';

interface Props {
  item: PrescriptionItem;
  checked: boolean;
  onChange: (checked: boolean) => void;
  missing: boolean;
  onResolve: (medicineId: string) => Promise<unknown>;
  onReload: () => unknown;
}

/** An item to confirm; one that was typed as text first gets its catalog medicine. */
export function VerifyItem({ item, onResolve, onReload, ...check }: Props) {
  const { t } = useTranslation('prescriptions');
  const name = useItemName()(item);
  return (
    <li className="space-y-3 rounded-md border border-line bg-surface p-4">
      <div className="flex flex-wrap justify-between gap-3">
        <div>
          <ItemMedicine item={item} />
        </div>
        <div>
          <ItemQuantity item={item} />
        </div>
      </div>
      <ItemDose item={item} />
      {item.isResolved ? <Check label={t('verify.itemChecked', { name })} {...check} /> : <ResolveItem name={name} onResolve={onResolve} onReload={onReload} />}
    </li>
  );
}

function ResolveItem({ name, onResolve, onReload }: { name: string } & Pick<Props, 'onResolve' | 'onReload'>) {
  const { t } = useTranslation('prescriptions');
  const medicines = useMedicineChoices();
  const [medicine, setMedicine] = useState<Choice | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);
  const resolve = async () => {
    setFailure(null);
    setBusy(true);
    try {
      await onResolve(medicine!.id); // this component closes: the item has its medicine now
    } catch (error) {
      setFailure(error);
      setBusy(false);
    }
  };
  return (
    <div className="space-y-3">
      <ErrorAlert error={failure} onReload={onReload} />
      <Combobox label={t('verify.medicineFor', { name })} hint={t('verify.resolveHelp')} value={medicine} onChange={setMedicine} {...medicines} />
      <Button variant="secondary" busy={busy} disabled={!medicine} onClick={() => void resolve()}>
        {t('verify.resolve')}
      </Button>
    </div>
  );
}
