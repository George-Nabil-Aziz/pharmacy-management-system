import { useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch } from '../../api/client';
import { asText, wholeText } from '../../lib/fields';
import { formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Button } from '../../ui/Button';
import { control } from '../../ui/Field';
import { useErrorText } from '../../ui/useErrorText';
import { MAX_UNITS, stocktakesPath, type StocktakeLine } from './stocktakes';

const COUNT = 'INVENTORY.INVALID_QUANTITY';
const quantity = wholeText(0, MAX_UNITS, COUNT).refine((v) => v !== '', COUNT);

/** The next field of the list, so that a whole shelf is counted without the mouse. */
function focusNext(input: HTMLInputElement) {
  const fields = [...document.querySelectorAll<HTMLInputElement>('[data-count]')];
  const next = fields[fields.indexOf(input) + 1];
  next?.focus();
  next?.select();
}

interface Props {
  branchId: string;
  stocktakeId: string;
  line: StocktakeLine;
  readOnly: boolean;
  /** Name of the line for screen readers. */
  name: string;
  /** When it was counted, for counts typed from paper; reads the field of the page. Null: now. */
  countedAt: () => string | null;
  onSaved: () => unknown;
}

/** The counted units of a line. Enter saves them and goes to the next line (US-04-24-AC2). */
export function CountCell({ branchId, stocktakeId, line, readOnly, name, countedAt, onSaved }: Props) {
  const { t } = useTranslation('stocktakes');
  const format = useFormatSettings();
  const errorText = useErrorText();
  const [text, setText] = useState<string | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const value = text ?? asText(line.countedQuantity);

  if (readOnly || !line.isOpen) return line.countedQuantity === null ? null : <span className="tabular-nums">{formatNumber(line.countedQuantity, format)}</span>;

  const save = async () => {
    const typed = quantity.safeParse(value);
    if (!typed.success) return setFailure(COUNT);
    setBusy(true);
    setFailure(null);
    try {
      await apiFetch(`${stocktakesPath(branchId)}/${stocktakeId}/lines/${line.id}`, { method: 'PUT', body: { countedQuantity: Number(typed.data), countedAt: countedAt() } });
      await onSaved();
      setText(null);
    } catch (error) {
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };
  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    if (busy) return;
    void save();
    if (quantity.safeParse(value).success) focusNext(e.currentTarget);
  };
  const changed = text !== null && text !== asText(line.countedQuantity);
  return (
    <div className="min-w-40">
      <div className="flex items-center gap-2">
        <input
          data-count
          aria-label={t('countOf', { name })}
          aria-invalid={failure ? true : undefined}
          aria-describedby={failure ? `count-${line.id}` : undefined}
          inputMode="numeric"
          dir="ltr"
          autoComplete="off"
          maxLength={9}
          className={`${control} max-w-28`}
          value={value}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={onKeyDown}
        />
        {changed && (
          <Button variant="secondary" busy={busy} aria-label={t('saveOf', { name })} onClick={() => void save()}>
            {t('common:save')}
          </Button>
        )}
      </div>
      {failure !== null && (
        <p id={`count-${line.id}`} role="alert" className="mt-1 text-sm text-danger">
          {errorText(failure)}
        </p>
      )}
      {line.countedAt && !changed && failure === null && (
        <p className="mt-1 text-sm text-muted">
          <bdi>{formatDateTime(line.countedAt, format)}</bdi>
        </p>
      )}
    </div>
  );
}
