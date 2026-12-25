import { useUrlFilters } from '../../lib/useUrlFilters';

export const DEFAULT_PRESET = 'ThisMonth';
/** Two dates of the user instead of a ready period. */
export const CUSTOM = 'Custom';

/** The period in the address as the API reads it: a ready period, whose dates the server decides, or two dates. */
export function usePeriod(): Record<string, string> {
  const { get } = useUrlFilters();
  return get('preset') === CUSTOM ? { from: get('from'), to: get('to') } : { preset: get('preset') || DEFAULT_PRESET };
}
