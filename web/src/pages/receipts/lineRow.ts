import type { KeyboardEvent } from 'react';

/** Columns of a line on a wide screen, also for the headings above them. */
export const COLUMNS = 'lg:grid-cols-[minmax(9rem,2fr)_minmax(6rem,1.2fr)_6rem_4.5rem_4.5rem_6.5rem_4.5rem_6.5rem_5.5rem]';

/** The errors of a line as one text: React Hook Form changes its error objects in place, so a comparison would miss it. */
export const errorCodes = (errors: object | undefined): string =>
  errors ? JSON.stringify(Object.fromEntries(Object.entries(errors as Record<string, { message?: string } | undefined>).map(([field, e]) => [field, e?.message]))) : '{}';

/**
 * Enter moves on instead of sending the form, because a scanner presses it after every code: from input to input of a line
 * (those with `data-enter`) or of the header (`data-header`), and then to the field for scanning.
 */
export function moveOnEnter(e: KeyboardEvent<HTMLFormElement>, scan: HTMLInputElement | null): void {
  if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement)) return;
  const handled = e.defaultPrevented; // a list took it to pick a choice
  e.preventDefault();
  if (handled || e.target === scan) return;
  const area = e.target.closest('[role=group], [data-header]');
  const inputs = [...(area?.querySelectorAll<HTMLInputElement>(area.hasAttribute('data-header') ? 'input' : 'input[data-enter]') ?? [])];
  const next = inputs[inputs.indexOf(e.target) + 1];
  const target = inputs.includes(e.target) && next ? next : scan;
  target?.focus();
  target?.select();
}
