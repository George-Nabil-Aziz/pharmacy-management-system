import { useId, type InputHTMLAttributes, type ReactNode, type Ref, type SelectHTMLAttributes } from 'react';
import { useErrorText } from './useErrorText';

const control = 'w-full rounded-md border border-field-line bg-surface px-3 py-2 disabled:opacity-60 aria-invalid:border-danger';

interface Shared {
  label: string;
  /** An error code or a key of the errors file. */
  error?: string;
  hint?: string;
}

function Wrapper({ id, label, error, hint, children }: Shared & { id: string; children: ReactNode }) {
  const errorText = useErrorText();
  return (
    <div>
      <label htmlFor={id} className="mb-1 block font-medium">
        {label}
      </label>
      {children}
      {hint && !error && (
        <p id={`${id}-note`} className="mt-1 text-sm text-muted">
          {hint}
        </p>
      )}
      {error && (
        <p id={`${id}-note`} role="alert" className="mt-1 text-sm text-danger">
          {errorText(error)}
        </p>
      )}
    </div>
  );
}

export function TextField({ label, error, hint, className = '', ...input }: Shared & InputHTMLAttributes<HTMLInputElement> & { ref?: Ref<HTMLInputElement> }) {
  const id = useId();
  return (
    <Wrapper id={id} label={label} error={error} hint={hint}>
      <input id={id} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}-note` : undefined} className={`${control} ${className}`} {...input} />
    </Wrapper>
  );
}

export function SelectField({ label, error, hint, children, ...select }: Shared & SelectHTMLAttributes<HTMLSelectElement> & { ref?: Ref<HTMLSelectElement> }) {
  const id = useId();
  return (
    <Wrapper id={id} label={label} error={error} hint={hint}>
      <select id={id} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}-note` : undefined} className={control} {...select}>
        {children}
      </select>
    </Wrapper>
  );
}
