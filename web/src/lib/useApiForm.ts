import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { get, useForm, type DefaultValues, type FieldValues, type Path } from 'react-hook-form';
import type { z } from 'zod';
import { ApiError, toFieldErrors } from '../api/client';

/**
 * React Hook Form with a Zod schema whose messages are error codes. Errors the server reports for a field of the form
 * appear under that field, also in rows (`rows[0].name`); anything else is returned as `failure` for the page to show.
 * `serverNames` lists the fields the server calls differently, by whole name or by one part of it: `{ password: 'newPassword' }`.
 */
export function useApiForm<T extends FieldValues>(schema: z.ZodType<T, T>, defaultValues: DefaultValues<T>, submit: (values: T) => Promise<unknown>, serverNames: Record<string, string> = {}) {
  const form = useForm<T, unknown, T>({ resolver: zodResolver(schema), defaultValues });
  const [failure, setFailure] = useState<unknown>(null);

  const formName = (serverName: string) => {
    const name = serverName.replace(/\[(\d+)\]/g, '.$1');
    return serverNames[name] ?? name.split('.').map((part) => serverNames[part] ?? part).join('.');
  };

  const onSubmit = form.handleSubmit(async (values) => {
    setFailure(null);
    try {
      await submit(values);
    } catch (error) {
      const fields = error instanceof ApiError ? Object.entries(toFieldErrors(error)).map(([name, code]) => [formName(name), code]).filter(([name]) => name.split('.')[0] in values) : [];
      fields.forEach(([name, code], i) => form.setError(name as Path<T>, { message: code }, { shouldFocus: i === 0 }));
      if (fields.length === 0) setFailure(error);
    }
  });

  const errorOf = (name: Path<T>): string | undefined => {
    const error = get(form.formState.errors, name) as { message?: unknown; root?: { message?: unknown } } | undefined;
    const message = error?.message ?? error?.root?.message;
    return typeof message === 'string' ? message : undefined;
  };

  /** Everything a field component needs: `<TextField label={…} {...field('city')} />`. */
  const field = (name: Path<T>) => ({ ...form.register(name), error: errorOf(name) });

  return { register: form.register, field, onSubmit, errorOf, failure, busy: form.formState.isSubmitting, form };
}
