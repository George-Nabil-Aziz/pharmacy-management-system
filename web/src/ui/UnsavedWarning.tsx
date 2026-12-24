import { useEffect, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { useBlocker } from 'react-router';
import { Button } from './Button';
import { Dialog, DialogActions } from './Dialog';

/** Asks before the user leaves a page with unsaved work. A navigation with the state `keepsForm` stays on the same form. */
export function UnsavedWarning({ unsaved }: { unsaved: RefObject<boolean> }) {
  const { t } = useTranslation();
  const blocker = useBlocker(({ currentLocation, nextLocation }) => unsaved.current && currentLocation.pathname !== nextLocation.pathname && !(nextLocation.state as { keepsForm?: boolean } | null)?.keepsForm);
  useEffect(() => {
    const warn = (e: BeforeUnloadEvent) => unsaved.current && e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [unsaved]);
  if (blocker.state !== 'blocked') return null;
  return (
    <Dialog title={t('unsaved.title')} onClose={() => blocker.reset()}>
      <p>{t('unsaved.text')}</p>
      <DialogActions>
        <Button variant="secondary" onClick={() => blocker.reset()}>
          {t('unsaved.stay')}
        </Button>
        <Button variant="danger" onClick={() => blocker.proceed()}>
          {t('unsaved.leave')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
