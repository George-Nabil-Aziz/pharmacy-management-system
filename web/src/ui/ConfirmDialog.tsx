import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorAlert } from './Alert';
import { Button } from './Button';
import { Dialog, DialogActions } from './Dialog';

interface Props {
  title: string;
  confirmLabel: string;
  danger?: boolean;
  /** Runs the action; the dialog closes when it succeeds and shows the error when it fails. */
  onConfirm: () => Promise<unknown>;
  onClose: () => void;
  /** Loads the newest version of the record after somebody else changed it (412). */
  onReload?: () => unknown;
  children: ReactNode;
}

/** Asks before an action. The focus starts on Cancel, so Enter alone never confirms. */
export function ConfirmDialog({ title, confirmLabel, danger = false, onConfirm, onClose, onReload, children }: Props) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<unknown>(null);

  const confirm = async () => {
    setBusy(true);
    setFailure(null);
    try {
      await onConfirm();
      onClose();
    } catch (error) {
      setFailure(error);
      setBusy(false);
    }
  };

  return (
    <Dialog title={title} onClose={onClose}>
      <div className="space-y-4">
        <ErrorAlert error={failure} onReload={onReload} />
        {children}
      </div>
      <DialogActions>
        <Button variant="secondary" onClick={onClose}>
          {t('cancel')}
        </Button>
        <Button variant={danger ? 'danger' : 'primary'} busy={busy} onClick={() => void confirm()}>
          {confirmLabel}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
