import { useQuery, type QueryKey } from '@tanstack/react-query';
import { useUrlFilters } from '../lib/useUrlFilters';
import { Combobox, type Choice } from './Combobox';

interface Props {
  /** Name of the filter in the address, which holds only the id. */
  name: string;
  label: string;
  queryKey: QueryKey;
  search: (text: string) => Promise<Choice[]>;
  minLength?: number;
  /** Reads the name of the chosen record, for a page opened from a link. */
  load: (id: string) => Promise<string>;
}

/** A filter of a list, kept in the address, whose values are searched for. */
export function FilterCombobox({ name, load, queryKey, ...combobox }: Props) {
  const { get, set } = useUrlFilters();
  const id = get(name);
  const chosen = useQuery({ queryKey: [...queryKey, 'name', id], queryFn: () => load(id), enabled: id !== '' });
  return <Combobox {...combobox} queryKey={queryKey} value={id && chosen.data !== undefined ? { id, label: chosen.data } : null} onChange={(choice) => set({ [name]: choice?.id ?? '' })} />;
}
