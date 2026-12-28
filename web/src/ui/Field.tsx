import { useEffect, useId, useState, type InputHTMLAttributes, type ReactNode, type Ref, type SelectHTMLAttributes, type TextareaHTMLAttributes } from 'react';
import { useErrorText } from './useErrorText';

/** Look of every input. */
export const control = 'w-full rounded-md border border-field-line bg-surface px-3 py-2 disabled:opacity-60 aria-invalid:border-danger';

interface Shared {
  label: string;
  /** An error code or a key of the errors file. */
  error?: string;
  hint?: string;
}

/** Label, hint and error around an input whose id is `id`. */
export function FieldFrame({ id, label, error, hint, children }: Shared & { id: string; children: ReactNode }) {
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
    <FieldFrame id={id} label={label} error={error} hint={hint}>
      <input id={id} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}-note` : undefined} className={`${control} ${className}`} {...input} />
    </FieldFrame>
  );
}

export function SelectField({ label, error, hint, children, ...select }: Shared & SelectHTMLAttributes<HTMLSelectElement> & { ref?: Ref<HTMLSelectElement> }) {
  const id = useId();
  return (
    <FieldFrame id={id} label={label} error={error} hint={hint}>
      <select id={id} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}-note` : undefined} className={control} {...select}>
        {children}
      </select>
    </FieldFrame>
  );
}

export function TextAreaField({ label, error, hint, ...textarea }: Shared & TextareaHTMLAttributes<HTMLTextAreaElement> & { ref?: Ref<HTMLTextAreaElement> }) {
  const id = useId();
  return (
    <FieldFrame id={id} label={label} error={error} hint={hint}>
      <textarea id={id} rows={3} aria-invalid={error ? true : undefined} aria-describedby={error || hint ? `${id}-note` : undefined} className={control} {...textarea} />
    </FieldFrame>
  );
}

type CheckboxProps = Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> & { ref?: Ref<HTMLInputElement> };

export function CheckboxField({ label, ...input }: { label: string } & CheckboxProps) {
  return (
    <label className="flex items-center gap-2">
      <input type="checkbox" className="size-4 accent-accent" {...input} />
      <span>{label}</span>
    </label>
  );
}

/** Several choices that belong to one form field: `<CheckboxGroup options={…} {...register('roleIds')} />`. */
export function CheckboxGroup({ label, error, options, ...input }: Omit<Shared, 'hint'> & { options: { value: string; label: string }[] } & CheckboxProps) {
  const errorText = useErrorText();
  const id = useId();
  return (
    <fieldset aria-describedby={error ? `${id}-note` : undefined}>
      <legend className="mb-1 font-medium">{label}</legend>
      <div className="flex flex-wrap gap-x-6 gap-y-2">
        {options.map((o) => (
          <CheckboxField key={o.value} {...input} label={o.label} value={o.value} />
        ))}
      </div>
      {error && (
        <p id={`${id}-note`} role="alert" className="mt-1 text-sm text-danger">
          {errorText(error)}
        </p>
      )}
    </fieldset>
  );
}

/** Searches while typing, from the second character on (the server needs two). */
export function SearchField({ label, value, onSearch }: { label: string; value: string; onSearch: (text: string) => void }) {
  const [text, setText] = useState(value);
  const wanted = text.trim().length < 2 ? '' : text.trim();
  useEffect(() => {
    if (wanted === value) return;
    const timer = setTimeout(() => onSearch(wanted), 300);
    return () => clearTimeout(timer);
  }, [wanted, value, onSearch]);
  return <TextField label={label} type="search" dir="auto" autoComplete="off" maxLength={100} value={text} onChange={(e) => setText(e.target.value)} />;
}
