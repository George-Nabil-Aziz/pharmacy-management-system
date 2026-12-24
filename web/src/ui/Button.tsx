import type { ButtonHTMLAttributes, InputHTMLAttributes, ReactNode, Ref } from 'react';
import { Link, type LinkProps } from 'react-router';

type Variant = 'primary' | 'secondary' | 'danger' | 'quiet';

const base = 'rounded-md px-4 py-2 font-medium disabled:cursor-not-allowed disabled:opacity-60';
const styles: Record<Variant, string> = {
  primary: 'bg-accent text-on-accent hover:bg-accent-strong',
  secondary: 'border border-field-line bg-surface hover:bg-accent-soft',
  danger: 'border border-danger text-danger hover:bg-danger-soft',
  quiet: 'text-accent hover:bg-accent-soft',
};

interface Props extends ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: Variant;
  /** Shows that the action is running and prevents a second click. */
  busy?: boolean;
  ref?: Ref<HTMLButtonElement>;
}

export function Button({ variant = 'primary', busy = false, disabled, className = '', type = 'button', ...rest }: Props) {
  return <button type={type} disabled={disabled || busy} aria-busy={busy} className={`${base} ${styles[variant]} ${className}`} {...rest} />;
}

interface FileButtonProps extends InputHTMLAttributes<HTMLInputElement> {
  children: ReactNode;
  onFile: (file: File) => void;
}

/** Chooses a file, or takes a photo with `capture`. The browser's own file control would speak the language of the browser. */
export function FileButton({ children, onFile, ...input }: FileButtonProps) {
  return (
    <label className={`relative cursor-pointer outline-offset-2 outline-accent has-focus-visible:outline-2 has-disabled:cursor-not-allowed has-disabled:opacity-60 ${base} ${styles.secondary}`}>
      <input
        type="file"
        className="sr-only"
        {...input}
        onChange={(e) => {
          const file = e.target.files?.[0];
          if (file) onFile(file);
          e.target.value = ''; // the same file can be chosen again
        }}
      />
      {children}
    </label>
  );
}

/** A link to a page that looks like a button. */
export function ButtonLink({ variant = 'primary', ...link }: LinkProps & { variant?: Variant }) {
  return <Link className={`${base} ${styles[variant]}`} {...link} />;
}
