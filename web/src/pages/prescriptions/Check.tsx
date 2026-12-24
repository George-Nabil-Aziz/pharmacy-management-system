import { useId } from 'react';
import { useTranslation } from 'react-i18next';

interface Props {
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
  /** The user tried to verify without this one. */
  missing: boolean;
}

/** One thing the pharmacist confirms. */
export function Check({ label, checked, onChange, missing }: Props) {
  const { t } = useTranslation('prescriptions');
  const id = useId();
  return (
    <div>
      <label className="flex items-start gap-2">
        <input type="checkbox" className="mt-1 size-4 shrink-0 accent-accent" checked={checked} aria-invalid={missing || undefined} aria-describedby={missing ? id : undefined} onChange={(e) => onChange(e.target.checked)} />
        <span>{label}</span>
      </label>
      {missing && (
        <p id={id} className="ms-6 text-sm text-danger">
          {t('verify.notConfirmed')}
        </p>
      )}
    </div>
  );
}
