import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { usePageTitle } from '../../lib/usePageTitle';
import { LanguageButton } from '../../layout/LanguageButton';

/** Frame of the pages shown before sign-in. */
export function AuthCard({ title, children }: { title: string; children: ReactNode }) {
  const { t } = useTranslation();
  usePageTitle(title);
  return (
    <main className="mx-auto flex min-h-screen w-full max-w-md flex-col justify-center gap-6 p-6">
      <div className="flex items-center justify-between">
        <p className="font-semibold text-accent">{t('appTitle')}</p>
        <LanguageButton />
      </div>
      <section className="rounded-lg border border-line bg-surface p-6">
        <h1 className="mb-5 text-2xl font-semibold">{title}</h1>
        {children}
      </section>
    </main>
  );
}
