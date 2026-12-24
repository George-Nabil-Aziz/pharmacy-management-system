import type { UseFormRegisterReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useSession } from '../../auth/session';
import { CheckboxGroup, SelectField } from '../../ui/Field';

interface Props {
  branchIds: UseFormRegisterReturn;
  defaultBranchId: UseFormRegisterReturn;
  /** The branches ticked now. */
  chosen: string[];
  error?: string;
}

/** Choice of branches in a form: `<BranchFields branchIds={register('branchIds')} … />`. */
export function BranchFields({ branchIds, defaultBranchId, chosen, error }: Props) {
  const { t } = useTranslation('users');
  const branches = useSession((s) => s.me!.branches);
  return (
    <>
      <CheckboxGroup label={t('branches')} error={error} options={branches.map((b) => ({ value: b.id, label: b.name }))} {...branchIds} />
      {chosen.length > 1 && (
        <SelectField label={t('defaultBranch')} {...defaultBranchId}>
          {branches
            .filter((b) => chosen.includes(b.id))
            .map((b) => (
              <option key={b.id} value={b.id}>
                {b.name}
              </option>
            ))}
        </SelectField>
      )}
    </>
  );
}
