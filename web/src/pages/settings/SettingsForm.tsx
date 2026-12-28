import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetchWithEtag, ApiError, toFieldErrors } from '../../api/client';
import { useFormatSettings, type Setting } from '../../lib/useFormatSettings';
import type { Versioned } from '../../lib/useRecord';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { Section } from '../../ui/Section';
import { UnsavedWarning } from '../../ui/UnsavedWarning';
import { SettingInput } from './SettingInput';
import { byArea, parseDraft, toDraft, valueText, type Definition, type Draft } from './settings';

interface Props {
  settings: Versioned<{ items: Setting[] }>;
  definitions: Definition[];
  /** Where to PATCH: `/settings/organization` or `/branches/{id}/settings`. */
  path: string;
  /** The level that is edited here; the source of its own values. */
  level: 'Organization' | 'Branch';
  canEdit: boolean;
  onSaved: (settings: Versioned<{ items: Setting[] }>) => void;
  /** Gives the newest settings, or the old ones when the server does not answer. */
  onReload: () => Promise<Reread>;
  /** Makes a branch follow the organization again. */
  onRemove?: (key: string) => Promise<Reread>;
}

interface Reread {
  data?: Versioned<unknown>;
}

const without = <T,>(all: Record<string, T>, key: string) => Object.fromEntries(Object.entries(all).filter(([k]) => k !== key));

/** Settings by area. Only what was changed is sent; everything is saved together or not at all. */
export function SettingsForm({ settings, definitions, path, level, canEdit, onSaved, onReload, onRemove }: Props) {
  const { t } = useTranslation('settings');
  const format = useFormatSettings();
  const [drafts, setDrafts] = useState<Record<string, Draft>>({});
  /** The version that the drafts change. Other parts of the page read the settings again at any time, which must not hide somebody else's change. */
  const [base, setBase] = useState(settings.etag);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [failure, setFailure] = useState<unknown>(null);
  const [state, setState] = useState<'idle' | 'busy' | 'saved'>('idle');
  const definition = (key: string) => definitions.find((d) => d.key === key)!;
  const changed = Object.keys(drafts).length;
  const unsaved = useRef(false);
  useEffect(() => {
    unsaved.current = changed > 0;
  }, [changed]);

  const change = (key: string, draft: Draft) => {
    setState('idle');
    const saved = toDraft(settings.data.items.find((i) => i.key === key)!.value);
    setErrors((all) => without(all, key));
    if (changed === 0) setBase(settings.etag);
    setDrafts((all) => (JSON.stringify(saved) === JSON.stringify(draft) ? without(all, key) : { ...all, [key]: draft }));
  };

  /** Runs a change and shows its errors: under the settings they belong to, the others at the top. */
  const run = async (action: () => Promise<void>) => {
    setState('busy');
    setErrors({});
    setFailure(null);
    try {
      await action();
      setState('saved');
    } catch (error) {
      const fields = error instanceof ApiError ? toFieldErrors(error) : {};
      const known = Object.fromEntries(Object.entries(fields).filter(([key]) => settings.data.items.some((i) => i.key === key)));
      setErrors(known);
      setFailure(Object.keys(known).length > 0 ? 'COMMON.VALIDATION_FAILED' : error);
      setState('idle');
    }
  };

  const save = (event: FormEvent) => {
    event.preventDefault();
    const values = Object.fromEntries(Object.entries(drafts).map(([key, draft]) => [key, parseDraft(definition(key), draft)]));
    const invalid = Object.keys(values).filter((key) => values[key] === undefined);
    if (invalid.length > 0) {
      setErrors(Object.fromEntries(invalid.map((key) => [key, 'SETTINGS.INVALID_VALUE'])));
      setFailure('COMMON.VALIDATION_FAILED');
      return;
    }
    void run(async () => {
      onSaved(await apiFetchWithEtag(path, { method: 'PATCH', body: { values }, ifMatch: base ?? undefined }));
      setDrafts({});
    });
  };

  const remove = (key: string) =>
    run(async () => {
      setBase((await onRemove!(key)).data?.etag ?? base);
      setDrafts((all) => without(all, key));
    });

  const discard = () => {
    setDrafts({});
    setErrors({});
    setFailure(null);
  };

  const reload = async () => {
    setBase((await onReload()).data?.etag ?? base);
    setFailure(null);
  };

  return (
    <form onSubmit={save} noValidate className="max-w-4xl">
      <UnsavedWarning unsaved={unsaved} />
      <fieldset disabled={!canEdit}>
        {byArea(settings.data.items).map(({ area, items }) => (
          <Section key={area} title={t(`areas.${area}`)}>
            <div className="divide-y divide-line rounded-md border border-line bg-surface">
              {items.map((item) => {
                const d = definition(item.key);
                const own = item.source === level;
                return (
                  <div key={item.key} data-setting={item.key} className="grid items-start gap-x-6 gap-y-3 p-4 md:grid-cols-[2fr_1fr]">
                    <SettingInput definition={d} draft={drafts[item.key] ?? toDraft(item.value)} error={errors[item.key]} onChange={(draft) => change(item.key, draft)} />
                    <div className="space-y-2 text-sm text-muted">
                      <Badge tone={own ? 'good' : 'neutral'}>{t(`sources.${item.source}`)}</Badge>
                      {own && (
                        <p>
                          {t(level === 'Branch' ? 'inherited' : 'default')} <bdi>{valueText(d, item.inheritedValue, format, t)}</bdi>
                        </p>
                      )}
                      {own && onRemove && canEdit && (
                        <Button variant="quiet" disabled={state === 'busy'} onClick={() => void remove(item.key)}>
                          {t('useInherited')}
                        </Button>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          </Section>
        ))}
      </fieldset>
      {canEdit && (
        <div className="sticky bottom-0 space-y-3 border-t border-line bg-page py-4">
          <ErrorAlert error={failure} onReload={reload} />
          {state === 'saved' && <Alert>{t('common:saved')}</Alert>}
          <div className="flex flex-wrap items-center gap-3">
            <Button type="submit" busy={state === 'busy'} disabled={changed === 0}>
              {t('common:save')}
            </Button>
            <Button variant="secondary" disabled={changed === 0 || state === 'busy'} onClick={discard}>
              {t('discard')}
            </Button>
            {changed > 0 && <span className="text-muted">{t('unsaved', { count: changed })}</span>}
          </div>
        </div>
      )}
    </form>
  );
}
