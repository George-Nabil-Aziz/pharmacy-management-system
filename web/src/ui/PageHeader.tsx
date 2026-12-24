import type { ReactNode } from 'react';
import { usePageTitle } from '../lib/usePageTitle';

/** Title of a page with its main actions beside it. */
export function PageHeader({ title, description, children }: { title: string; description?: ReactNode; children?: ReactNode }) {
  usePageTitle(title);
  return (
    <div className="mb-6 flex flex-wrap items-start justify-between gap-4">
      <div>
        <h1 className="text-2xl font-semibold">
          <bdi>{title}</bdi>
        </h1>
        {description && <div className="mt-1 text-muted">{description}</div>}
      </div>
      {children && <div className="flex flex-wrap gap-3">{children}</div>}
    </div>
  );
}
