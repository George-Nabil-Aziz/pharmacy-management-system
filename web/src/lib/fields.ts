import { z } from 'zod';
import { toWesternDigits } from './format';

/** Zod fields shared by the forms. Numbers stay text until they are sent, so no amount ever becomes a floating point number. `digits` accepts Arabic-Indic ones. */
export const digits = z.string().transform((v) => toWesternDigits(v).trim());

export const requiredText = z.string().trim().min(1, 'COMMON.REQUIRED');

/** A positive decimal with at most `decimals` places; empty is allowed. Send it as it is: the API reads numbers from text. */
export const decimalText = (decimals: number, code: string) => digits.refine((v) => v === '' || (/^\d{1,15}(\.\d+)?$/.test(v) && (v.split('.')[1] ?? '').length <= decimals), code);

/** A whole number from `min` to `max`; empty is allowed. */
export const wholeText = (min: number, max: number, code = 'COMMON.OUT_OF_RANGE') => digits.refine((v) => v === '' || (/^\d{1,9}$/.test(v) && Number(v) >= min && Number(v) <= max), code);

/** What an empty input means to the API. */
export const orNull = (text: string) => (text.trim() === '' ? null : text.trim());

export const wholeOrNull = (text: string) => (text === '' ? null : Number(text));

/** A saved value as the text of its input. */
export const asText = (value: string | number | null | undefined) => (value === null || value === undefined ? '' : String(value));
