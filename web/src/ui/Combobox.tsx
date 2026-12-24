import { useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { useEffect, useId, useRef, useState, type KeyboardEvent, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import { control, FieldFrame } from './Field';

export interface Choice {
  id: string;
  label: string;
}

interface Props {
  label: string;
  error?: string;
  hint?: string;
  value: Choice | null;
  onChange: (choice: Choice | null) => void;
  /** Where the found choices are kept; the typed text is added to it. */
  queryKey: QueryKey;
  search: (text: string) => Promise<Choice[]>;
  /** Letters to type before the search starts, where the server needs some. */
  minLength?: number;
  ref?: Ref<HTMLInputElement>;
}

/**
 * Choice from a list too long for a select: type a part of the name, then pick with the arrows and Enter or the mouse.
 * A barcode scanner works too: it types and presses Enter before the list is there, so Enter then searches at once and
 * takes the only match.
 */
export function Combobox({ label, error, hint, value, onChange, queryKey, search, minLength = 0, ref }: Props) {
  const { t } = useTranslation();
  const id = useId();
  const queries = useQueryClient();
  const latest = useRef(''); // what is typed now, for an answer that arrives later
  /** What is being typed; null while the chosen value is shown. */
  const [typed, setTyped] = useState<string | null>(null);
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const text = useDelayed((typed ?? '').trim());
  const tooShort = text.length < minLength;
  const found = useQuery({ queryKey: [...queryKey, text], queryFn: () => search(text), enabled: open && !tooShort });
  const choices = (!tooShort && found.data) || [];

  const finish = () => {
    latest.current = '';
    setOpen(false);
    setTyped(null);
  };
  const choose = (choice: Choice | null) => {
    onChange(choice);
    finish();
  };
  const pick = async () => {
    const wanted = latest.current.trim();
    if (wanted === text) {
      if (choices[active]) choose(choices[active]);
      if (!found.isPending) return;
    }
    if (wanted.length < Math.max(minLength, 1)) return;
    const matches = await queries.fetchQuery({ queryKey: [...queryKey, wanted], queryFn: () => search(wanted) }).catch(() => []); // the list shows the failure
    if (matches.length === 1 && latest.current.trim() === wanted) choose(matches[0]);
  };
  const show = () => {
    setOpen(true);
    setActive(0);
  };
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (!open) show();
      else if (choices.length > 0) setActive((active + (e.key === 'ArrowDown' ? 1 : choices.length - 1)) % choices.length);
    } else if (e.key === 'Enter' && open) {
      e.preventDefault(); // picks a choice instead of sending the form
      void pick();
    } else if (e.key === 'Escape' && open) {
      e.preventDefault(); // closes the list, not the dialog around it
      finish();
    }
  };

  return (
    <FieldFrame id={id} label={label} error={error} hint={hint}>
      <div className="relative">
        <input
          ref={ref}
          id={id}
          role="combobox"
          autoComplete="off"
          dir="auto"
          maxLength={100}
          aria-expanded={open}
          aria-controls={`${id}-list`}
          aria-autocomplete="list"
          aria-activedescendant={open && choices[active] ? `${id}-${active}` : undefined}
          aria-invalid={error ? true : undefined}
          aria-describedby={error || hint ? `${id}-note` : undefined}
          placeholder={t('typeToSearch')}
          className={control}
          value={typed ?? value?.label ?? ''}
          onChange={(e) => {
            latest.current = e.target.value;
            setTyped(e.target.value);
            show();
          }}
          onClick={show}
          onKeyDown={onKeyDown}
          onBlur={() => (typed?.trim() === '' ? choose(null) : finish())}
        />
        {open && (
          <div className="absolute z-10 mt-1 max-h-60 w-full overflow-y-auto rounded-md border border-line bg-surface shadow-lg">
            <ul id={`${id}-list`} role="listbox" aria-label={label}>
              {choices.map((choice, i) => (
                <li
                  key={choice.id}
                  id={`${id}-${i}`}
                  role="option"
                  aria-selected={i === active}
                  className={`cursor-pointer px-3 py-2 ${i === active ? 'bg-accent-soft' : ''}`}
                  onMouseDown={(e) => e.preventDefault()} // the input keeps the focus
                  onMouseEnter={() => setActive(i)}
                  onClick={() => choose(choice)}
                >
                  <bdi>{choice.label}</bdi>
                </li>
              ))}
            </ul>
            {choices.length === 0 && (
              <p role="status" className="px-3 py-2 text-muted">
                {t(tooShort ? 'typeToSearch' : found.isPending ? 'loading' : found.isError ? 'listFailed' : 'noMatches')}
              </p>
            )}
          </div>
        )}
      </div>
    </FieldFrame>
  );
}

/** The text once typing paused. */
function useDelayed(text: string): string {
  const [delayed, setDelayed] = useState(text);
  useEffect(() => {
    const timer = setTimeout(() => setDelayed(text), 250);
    return () => clearTimeout(timer);
  }, [text]);
  return delayed;
}
