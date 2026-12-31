import { useTranslation } from 'react-i18next';
import { SelectField, TextAreaField, TextField } from '../../ui/Field';
import type { Definition, Draft } from './settings';

interface Props {
  definition: Definition;
  draft: Draft;
  error?: string;
  onChange: (draft: Draft) => void;
}

/** The right input for the type of a setting. */
export function SettingInput({ definition: d, draft, error, onChange }: Props) {
  const { t, i18n } = useTranslation('settings');
  const label = i18n.exists(`settings:names.${d.key}`) ? t(`names.${d.key}`) : d.key;
  const help = i18n.exists(`settings:help.${d.key}`) ? t(`help.${d.key}`) : undefined;

  if (typeof draft === 'object') {
    return (
      <fieldset>
        <legend className="mb-1 font-medium">{label}</legend>
        <p className="mb-2 text-sm text-muted">{help}</p>
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-3">
          {Object.entries(draft).map(([role, text]) => (
            <TextField key={role} label={t(`roles.${role}`)} dir="ltr" inputMode="decimal" value={text} error={error} onChange={(e) => onChange({ ...draft, [role]: e.target.value })} />
          ))}
        </div>
      </fieldset>
    );
  }

  const shared = { label, hint: help, error, value: draft };
  switch (d.type) {
    case 'Boolean':
    case 'Enum': {
      const values = d.type === 'Boolean' ? ['true', 'false'] : d.values!;
      const text = (value: string) => (d.type === 'Boolean' ? t(value === 'true' ? 'common:yes' : 'common:no') : t(`options.${d.key}.${value}`));
      return (
        <SelectField {...shared} disabled={values.length < 2} onChange={(e) => onChange(e.target.value)}>
          {values.map((v) => (
            <option key={v} value={v}>
              {text(v)}
            </option>
          ))}
        </SelectField>
      );
    }
    case 'Text':
      return <TextAreaField {...shared} dir="auto" maxLength={d.maxLength ?? undefined} onChange={(e) => onChange(e.target.value)} />;
    case 'Time':
      return <TextField {...shared} type="time" step={(d.minuteStep ?? 1) * 60} dir="ltr" onChange={(e) => onChange(e.target.value)} />;
    default: {
      const range = d.max === null ? t('atLeast', { min: d.min ?? 0 }) : t('range', { min: d.min ?? 0, max: d.max });
      return <TextField {...shared} hint={help ? `${help} ${range}` : range} dir="ltr" inputMode={d.type === 'Money' || d.type === 'Percent' ? 'decimal' : 'numeric'} onChange={(e) => onChange(e.target.value)} />;
    }
  }
}
