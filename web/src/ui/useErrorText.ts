import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/client';

/**
 * Turns an error code or an ApiError into a sentence in the user's language: our own text for known codes, the
 * server's message for the rest (FR-10-049).
 */
export function useErrorText(): (error: unknown) => string {
  const { t, i18n } = useTranslation('errors');
  const known = (code: string) => i18n.exists(code, { ns: 'errors', keySeparator: false });
  return (error) => {
    const code = error instanceof ApiError ? error.code : String(error);
    if (known(code)) {
      const seconds = error instanceof ApiError ? error.extensions.retryAfterSeconds : undefined;
      return t(code, { keySeparator: false, minutes: typeof seconds === 'number' ? Math.ceil(seconds / 60) : undefined });
    }
    return error instanceof ApiError && error.message ? error.message : t('COMMON.UNKNOWN', { keySeparator: false });
  };
}
