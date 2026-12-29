import type { FormEventHandler, ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorAlert } from './Alert';
import { Button } from './Button';
import { Dialog, DialogActions } from './Dialog';
import { useTypedValues } from './useTypedValues';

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

/** A form in a dialog, with its error message and its buttons. It asks before typed values are lost. */
export function FormDialog({ title, onSubmit, failure, busy, onClose, onReload, submitLabel, danger = false, wide, children }: Props) {
  const { t } = useTranslation();
  const typed = useTypedValues(onClose, busy);
  return (
    <Dialog title={title} onClose={onClose} mayClose={typed.mayClose} wide={wide}>
      <form onSubmit={onSubmit} noValidate {...typed.formProps}>
        <div className="space-y-4">
          <ErrorAlert error={failure} onReload={onReload} />
          {children}
        </div>
        <DialogActions>
          <Button variant="secondary" onClick={typed.close}>
            {t('cancel')}
          </Button>
          <Button type="submit" variant={danger ? 'danger' : 'primary'} busy={busy}>
            {submitLabel ?? t('save')}
          </Button>
        </DialogActions>
      </form>
      {typed.question}
    </Dialog>
  );
}
