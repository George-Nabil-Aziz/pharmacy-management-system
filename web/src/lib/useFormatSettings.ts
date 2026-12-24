import { useQuery } from '@tanstack/react-query';
import { apiFetchWithEtag } from '../api/client';
import { useActiveBranch } from '../auth/session';
import { usePreferences } from '../stores/preferences';
import { DEFAULT_FORMAT, type FormatSettings } from './format';

export interface Setting {
  key: string;
  value: unknown;
  source: 'Default' | 'Organization' | 'Branch';
  /** The value that applies when this one is removed. */
  inheritedValue: unknown;
  /** False when the setting can only be changed for the whole organization. */
  overridable: boolean;
}

export const ORGANIZATION_SETTINGS = ['org', 'settings'];

/** Settings of the organization; every signed-in user may read them. */
export function useOrganizationSettings() {
  return useQuery({ queryKey: ORGANIZATION_SETTINGS, queryFn: () => apiFetchWithEtag<{ items: Setting[] }>('/settings/organization') });
}

/** One setting of the organization, or `fallback` until the settings are there. */
export function useOrganizationSetting<T>(key: string, fallback: T): T {
  const items = useOrganizationSettings().data?.data.items;
  return (items?.find((i) => i.key === key)?.value as T | undefined) ?? fallback;
}

/** How to show dates, numbers and money to this user: pass it to the functions of lib/format. */
export function useFormatSettings(): FormatSettings {
  const language = usePreferences((s) => s.language);
  const timeZone = useActiveBranch()?.timeZone ?? DEFAULT_FORMAT.timeZone;
  const items = useOrganizationSettings().data?.data.items;
  const setting = <T>(key: string, fallback: T) => (items?.find((i) => i.key === key)?.value as T | undefined) ?? fallback;
  return {
    language,
    timeZone,
    digitStyle: setting('DigitStyle', DEFAULT_FORMAT.digitStyle),
    dateFormat: setting('DateFormat', DEFAULT_FORMAT.dateFormat),
    timeFormat: setting('TimeFormat', DEFAULT_FORMAT.timeFormat),
    currency: setting('Currency', DEFAULT_FORMAT.currency),
  };
}
