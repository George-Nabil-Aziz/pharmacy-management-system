import { useEffect, useMemo, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useUnsavedWork } from './unsavedWork';
import { Question } from './UnsavedWarning';

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
const isControl = (element: EventTarget): element is Control => element instanceof HTMLInputElement || element instanceof HTMLSelectElement || element instanceof HTMLTextAreaElement;
const isBox = (control: Control): control is HTMLInputElement => control instanceof HTMLInputElement && (control.type === 'checkbox' || control.type === 'radio');
const valueOf = (control: Control) => (isBox(control) ? String(control.checked) : control.value);

/**
 * Asks before a dialog is closed with typed values in it (Esc, Cancel, or the Back button of the browser). It looks at the controls of
 * the form, so it works for every form without knowing its fields. A form with a password never asks: nobody wants to keep that.
 */
export function useTypedValues(onClose: () => void, busy: boolean) {
  const { t } = useTranslation();
  const before = useRef(new Map<Control, string | null>());
  const saving = useRef(false);
  useEffect(() => {
    saving.current = busy;
  }, [busy]);
  const [asking, setAsking] = useState(false);
  const typed = useMemo(
    () => ({
      get current() {
        const controls = [...before.current].filter(([control]) => control.isConnected);
        return !saving.current && !controls.some(([c]) => c.form?.querySelector('[type=password]')) && controls.some(([control, value]) => valueOf(control) !== value);
      },
    }),
    [],
  );
  useUnsavedWork(typed);
  return {
    /** For the form: what each control has when the user comes to it. */
    formProps: {
      onFocus: ({ target }: SyntheticEvent) => {
        if (isControl(target) && !before.current.has(target)) before.current.set(target, valueOf(target));
      },
      // Not every browser gives the focus to a box that is clicked.
      onChange: ({ target }: SyntheticEvent) => {
        if (isControl(target) && !before.current.has(target)) before.current.set(target, isBox(target) ? String(!target.checked) : null);
      },
    },
    /** For the dialog: false when the user is asked first. */
    mayClose: () => {
      if (!typed.current) return true;
      setAsking(true);
      return false;
    },
    /** For the button that closes the dialog. */
    close: () => (typed.current ? setAsking(true) : onClose()),
    question: asking && <Question text={t('unsaved.closeText')} stay={t('unsaved.keep')} leave={t('unsaved.discard')} onStay={() => setAsking(false)} onLeave={onClose} />,
  };
}
