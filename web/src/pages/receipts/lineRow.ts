/** Columns of a line on a wide screen, also for the headings above them. */
export const COLUMNS = 'lg:grid-cols-[minmax(9rem,2fr)_minmax(6rem,1.2fr)_6rem_4.5rem_4.5rem_6.5rem_4.5rem_6.5rem_5.5rem]';

/** The errors of a line as one text: React Hook Form changes its error objects in place, so a comparison would miss it. */
export const errorCodes = (errors: object | undefined): string =>
  errors ? JSON.stringify(Object.fromEntries(Object.entries(errors as Record<string, { message?: string } | undefined>).map(([field, e]) => [field, e?.message]))) : '{}';
