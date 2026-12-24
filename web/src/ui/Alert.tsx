import type { ReactNode } from 'react';
import { useErrorText } from './useErrorText';

export function Alert({ tone = 'info', children }: { tone?: 'info' | 'warning' | 'danger'; children: ReactNode }) {
  const tones = { info: 'bg-accent-soft', warning: 'bg-warning-soft text-warning', danger: 'bg-danger-soft text-danger' };
  return (
    <div role={tone === 'danger' ? 'alert' : 'status'} className={`rounded-md px-4 py-3 ${tones[tone]}`}>
      {children}
    </div>
  );
}

/** Shows a failed request; renders nothing when there is no error. */
export function ErrorAlert({ error }: { error: unknown }) {
  const errorText = useErrorText();
  return error ? <Alert tone="danger">{errorText(error)}</Alert> : null;
}
