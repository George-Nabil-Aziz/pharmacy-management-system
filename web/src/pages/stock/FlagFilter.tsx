import { useUrlFilters } from '../../lib/useUrlFilters';
import { CheckboxField } from '../../ui/Field';

/** A yes-or-nothing filter kept in the address. */
export function FlagFilter({ name, label }: { name: string; label: string }) {
  const { get, set } = useUrlFilters();
  return <CheckboxField label={label} checked={get(name) === 'true'} onChange={(e) => set({ [name]: e.target.checked ? 'true' : '' })} />;
}
