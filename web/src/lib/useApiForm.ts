import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm, type DefaultValues, type FieldValues, type Path } from 'react-hook-form';
import type { z } from 'zod';
import { ApiError, toFieldErrors } from '../api/client';

/**
 * React Hook Form with a Zod schema whose messages are error codes. Errors the server reports for a field of the form
 * appear under that field; anything else is returned as `failure` for the page to show. `serverNames` lists the fields
 * the server calls differently: `{ password: 'newPassword' }`.
 */
export function useApiForm<T extends FieldValues>(schema: z.ZodType<T, T>, defaultValues: DefaultValues<T>, submit: (values: T) => Promise<unknown>, serverNames: Record<string, Path<T>> = {}) {
  const form = useForm<T, unknown, T>({ resolver: zodResolver(schema), defaultValues });
  const [failure, setFailure] = useState<unknown>(null);

  const onSubmit = form.handleSubmit(async (values) => {
    setFailure(null);
    try {
      await submit(values);
    } catch (error) {
      const fields = error instanceof ApiError ? Object.entries(toFieldErrors(error)).map(([name, code]) => [serverNames[name] ?? name, code]).filter(([name]) => name in values) : [];
      for (const [name, code] of fields) form.setError(name as Path<T>, { message: code });
      if (fields.length === 0) setFailure(error);
    }
  });

  const errorOf = (name: keyof T): string | undefined => {
    const message = form.formState.errors[name]?.message;
    return typeof message === 'string' ? message : undefined;
  };

  /** Everything a field component needs: `<TextField label={…} {...field('city')} />`. */
  const field = (name: Path<T>) => ({ ...form.register(name), error: errorOf(name) });

  return { register: form.register, field, onSubmit, errorOf, failure, busy: form.formState.isSubmitting, form };
}
