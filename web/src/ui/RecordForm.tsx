import { useEffect, useRef, type FormEventHandler, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Alert, ErrorAlert } from './Alert';
import { Button } from './Button';
import { UnsavedWarning } from './UnsavedWarning';

interface Props {
  onSubmit: FormEventHandler;
  failure: unknown;
  busy: boolean;
  /** Without the permission to change it, the record is only shown. */
  canEdit: boolean;
  onReload: () => unknown;
  /** Says that the last save succeeded, until the next one. */
  saved: boolean;
  /** Has changes that would be lost by leaving the page. */
  isDirty: boolean;
  children: ReactNode;
}

/** A page-sized form of one record. */
export function RecordForm({ onSubmit, failure, busy, canEdit, onReload, saved, isDirty, children }: Props) {
  const { t } = useTranslation();
  const unsaved = useRef(false);
  useEffect(() => {
    unsaved.current = isDirty;
  }, [isDirty]);
  return (
    <form onSubmit={onSubmit} noValidate className="max-w-4xl space-y-4">
      <UnsavedWarning unsaved={unsaved} />
      <ErrorAlert error={failure} onReload={onReload} />
      {saved && !failure && !busy && <Alert>{t('saved')}</Alert>}
      <fieldset disabled={!canEdit} className="grid items-start gap-4 sm:grid-cols-2">
        {children}
      </fieldset>
      {canEdit && (
        <Button type="submit" busy={busy}>
          {t('save')}
        </Button>
      )}
    </form>
  );
}
