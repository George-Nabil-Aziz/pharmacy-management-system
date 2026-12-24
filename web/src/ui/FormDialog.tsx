import type { FormEventHandler, ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorAlert } from './Alert';
import { Button } from './Button';
import { Dialog, DialogActions } from './Dialog';

interface Props {
  title: string;
  /** These three come from useApiForm. */
  onSubmit: FormEventHandler;
  failure: unknown;
  busy: boolean;
  onClose: () => void;
  /** Loads the newest version of the record after somebody else changed it (412). */
  onReload?: () => unknown;
  submitLabel?: string;
  danger?: boolean;
  wide?: boolean;
  children: ReactNode;
}

/** A form in a dialog, with its error message and its buttons. */
export function FormDialog({ title, onSubmit, failure, busy, onClose, onReload, submitLabel, danger = false, wide, children }: Props) {
  const { t } = useTranslation();
  return (
    <Dialog title={title} onClose={onClose} wide={wide}>
      <form onSubmit={onSubmit} noValidate>
        <div className="space-y-4">
          <ErrorAlert error={failure} onReload={onReload} />
          {children}
        </div>
        <DialogActions>
          <Button variant="secondary" onClick={onClose}>
            {t('cancel')}
          </Button>
          <Button type="submit" variant={danger ? 'danger' : 'primary'} busy={busy}>
            {submitLabel ?? t('save')}
          </Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
