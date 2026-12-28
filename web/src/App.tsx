import { useQueryClient } from '@tanstack/react-query';
import { Suspense, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { createBrowserRouter, RouterProvider } from 'react-router';
import { restoreSession } from './auth/actions';
import { useSession } from './auth/session';
import './i18n';
import { routes } from './routes';
import { forgetSearches } from './stores/patientSearch';
import { usePreferences } from './stores/preferences';
import { Alert } from './ui/Alert';
import { Button } from './ui/Button';
import { Loading } from './ui/QueryView';

export default function App() {
  // Until the first texts are there. They take a moment, so nothing is shown instead of a flash of "loading".
  return (
    <Suspense fallback={null}>
      <Main />
    </Suspense>
  );
}

function Main() {
  const { language, theme } = usePreferences();
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const status = useSession((s) => s.status);
  const [router] = useState(() => createBrowserRouter(routes));

  useEffect(() => {
    void restoreSession();
  }, []);

  useEffect(() => {
    // The direction changes together with the texts, which may have to be loaded first.
    void i18n.changeLanguage(language).then(() => {
      if (usePreferences.getState().language !== language) return;
      document.documentElement.lang = language;
      document.documentElement.dir = language === 'ar' ? 'rtl' : 'ltr';
    });
  }, [language, i18n]);

  // The next user of this browser must not see what the last one loaded or searched for.
  useEffect(() => {
    if (status !== 'signedOut') return;
    queryClient.clear();
    forgetSearches();
  }, [status, queryClient]);

  useEffect(() => {
    const system = window.matchMedia?.('(prefers-color-scheme: dark)');
    const apply = () => document.documentElement.classList.toggle('dark', theme === 'dark' || (theme === 'system' && (system?.matches ?? false)));
    apply();
    system?.addEventListener('change', apply);
    return () => system?.removeEventListener('change', apply);
  }, [theme]);

  if (status === 'unknown') return <Loading />;
  if (status === 'unavailable') {
    return (
      <main className="mx-auto max-w-md space-y-4 p-6">
        <Alert tone="danger">{t('serverUnavailable')}</Alert>
        <Button
          onClick={() => {
            useSession.setState({ status: 'unknown' });
            void restoreSession();
          }}
        >
          {t('retry')}
        </Button>
      </main>
    );
  }
  return (
    <Suspense fallback={<Loading />}>
      <RouterProvider router={router} />
    </Suspense>
  );
}
