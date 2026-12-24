import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorAlert } from './Alert';
import { Button } from './Button';

interface Query<T> {
  data: T | undefined;
  error: unknown;
  refetch: () => unknown;
}

/** Shows the data of a query; until it is there, that it is loading or why it failed. */
export function QueryView<T>({ query, children }: { query: Query<T>; children: (data: T) => ReactNode }) {
  const { t } = useTranslation();
  return (
    <>
      {Boolean(query.error) && (
        <div className="mb-4 space-y-3">
          <ErrorAlert error={query.error} />
          <Button variant="secondary" onClick={() => void query.refetch()}>
            {t('retry')}
          </Button>
        </div>
      )}
      {query.data !== undefined ? children(query.data) : !query.error && <Loading />}
    </>
  );
}

export function Loading() {
  const { t } = useTranslation();
  return (
    <p role="status" className="py-6 text-muted">
      {t('loading')}
    </p>
  );
}

/** Next page of a list made with useCursorList. */
export function LoadMore({ query }: { query: { hasNextPage: boolean; isFetchingNextPage: boolean; fetchNextPage: () => unknown } }) {
  const { t } = useTranslation();
  if (!query.hasNextPage) return null;
  return (
    <Button variant="secondary" busy={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()} className="mt-4">
      {t('loadMore')}
    </Button>
  );
}
