import { useEffect, useRef, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { useBlocker } from 'react-router';
import { Button } from './Button';
import { Dialog, DialogActions } from './Dialog';
import { hasUnsavedWork, useUnsavedWork } from './unsavedWork';

/** Asks before the user leaves a page with unsaved work. A navigation with the state `keepsForm` stays on the same form. */
export function UnsavedWarning({ unsaved }: { unsaved: RefObject<boolean> }) {
  useUnsavedWork(unsaved);
  return null;
}

/** The same for a form that is saved as a whole. Say no while it is being saved: a page that is left then has its values on the server. */
export function UnsavedForm({ unsaved }: { unsaved: boolean }) {
  const current = useRef(false);
  useEffect(() => {
    current.current = unsaved;
  }, [unsaved]);
  useUnsavedWork(current);
  return null;
}

/** The question itself; once in the frame of all pages. */
export function UnsavedQuestion() {
  const { t } = useTranslation();
  const blocker = useBlocker(({ currentLocation, nextLocation }) => hasUnsavedWork() && currentLocation.pathname !== nextLocation.pathname && !(nextLocation.state as { keepsForm?: boolean } | null)?.keepsForm);
  useEffect(() => {
    const warn = (e: BeforeUnloadEvent) => hasUnsavedWork() && e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, []);
  if (blocker.state !== 'blocked') return null;
  return <Question text={t('unsaved.text')} stay={t('unsaved.stay')} leave={t('unsaved.leave')} onStay={() => blocker.reset()} onLeave={() => blocker.proceed()} />;
}

export function Question({ text, stay, leave, onStay, onLeave }: { text: string; stay: string; leave: string; onStay: () => void; onLeave: () => void }) {
  const { t } = useTranslation();
  return (
    <Dialog title={t('unsaved.title')} onClose={onStay}>
      <p>{text}</p>
      <DialogActions>
        <Button variant="secondary" onClick={onStay}>
          {stay}
        </Button>
        <Button variant="danger" onClick={onLeave}>
          {leave}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
