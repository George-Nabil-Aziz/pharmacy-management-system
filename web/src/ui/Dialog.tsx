import { useId, useLayoutEffect, useRef, type ReactNode } from 'react';

/**
 * A modal window, open for as long as it is rendered. The native element keeps the focus inside, closes on Esc and gives
 * the focus back to the button that opened it. The focus starts on the first control, or on the one with `data-autofocus`.
 * `mayClose` is asked first when the user closes it with Esc.
 */
export function Dialog({ title, onClose, mayClose = () => true, wide = false, children }: { title: string; onClose: () => void; mayClose?: () => boolean; wide?: boolean; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  useLayoutEffect(() => {
    const dialog = ref.current!;
    dialog.showModal();
    dialog.querySelector<HTMLElement>('[data-autofocus]')?.focus();
    return () => dialog.close();
  }, []);
  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      onCancel={(e) => {
        if (e.target === ref.current && !mayClose()) e.preventDefault();
      }}
      // The event arrives late; when the dialog is open again it belongs to an earlier render.
      onClose={(e) => {
        if (e.target !== ref.current || ref.current.open) return;
        // A browser does not let a page refuse a second Esc.
        if (mayClose()) onClose();
        else ref.current.showModal();
      }}
      className={`m-auto max-h-[90vh] w-[calc(100%-2rem)] overflow-y-auto rounded-lg border border-line bg-surface p-6 text-ink backdrop:bg-black/50 ${wide ? 'max-w-3xl' : 'max-w-lg'}`}
    >
      <h2 id={titleId} className="mb-4 text-xl font-semibold">
        {title}
      </h2>
      {children}
    </dialog>
  );
}

/** Buttons at the end of a dialog. */
export function DialogActions({ children }: { children: ReactNode }) {
  return <div className="mt-6 flex flex-wrap justify-end gap-3">{children}</div>;
}
