import { useId, type InputHTMLAttributes, type Ref } from 'react';
import { Button } from '../../ui/Button';
import { control } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';

/** A narrow input; on a wide screen the heading of its column is visible instead of the label. */
export function LineField({ label, labelShown = false, error, ...input }: { label: string; labelShown?: boolean; error?: string; ref?: Ref<HTMLInputElement> } & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  const errorText = useErrorText();
  return (
    <div className="min-w-0">
      <label htmlFor={id} className={`mb-1 block text-sm font-medium ${labelShown ? '' : 'lg:sr-only'}`}>
        {label}
      </label>
      <input id={id} autoComplete="off" aria-invalid={error ? true : undefined} aria-describedby={error ? `${id}-error` : undefined} className={`${control} px-2 py-1.5`} {...input} />
      {error && (
        <p id={`${id}-error`} role="alert" className="mt-1 text-sm text-danger">
          {errorText(error)}
        </p>
      )}
    </div>
  );
}

export function LineButton({ label, expanded, onClick, children }: { label: string; expanded?: boolean; onClick: () => void; children: string }) {
  return (
    <Button variant="quiet" className="px-2! py-0.5! text-sm" aria-label={label} aria-expanded={expanded} onClick={onClick}>
      {children}
    </Button>
  );
}
