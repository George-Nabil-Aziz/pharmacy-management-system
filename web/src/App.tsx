import { useQueryClient } from '@tanstack/react-query';
import { Suspense, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { createBrowserRouter, RouterProvider } from 'react-router';
import { restoreSession } from './auth/actions';
import { useSession } from './auth/session';
import './i18n';
import { routes } from './routes';
import { usePreferences } from './stores/preferences';
import { Loading } from './ui/QueryView';

export default function App() {
  const { language, theme } = usePreferences();
  const { i18n } = useTranslation();
  const queryClient = useQueryClient();
  const status = useSession((s) => s.status);
  const [router] = useState(() => createBrowserRouter(routes));

  useEffect(() => {
    void restoreSession();
  }, []);

  useEffect(() => {
    void i18n.changeLanguage(language);
    document.documentElement.lang = language;
    document.documentElement.dir = language === 'ar' ? 'rtl' : 'ltr';
  }, [language, i18n]);

  // The next user of this browser must not see what the last one loaded.
  useEffect(() => {
    if (status === 'signedOut') queryClient.clear();
  }, [status, queryClient]);

  useEffect(() => {
    const system = window.matchMedia?.('(prefers-color-scheme: dark)');
    const apply = () => document.documentElement.classList.toggle('dark', theme === 'dark' || (theme === 'system' && (system?.matches ?? false)));
    apply();
    system?.addEventListener('change', apply);
    return () => system?.removeEventListener('change', apply);
  }, [theme]);

  if (status === 'unknown') return <Loading />;
  return (
    <Suspense fallback={<Loading />}>
      <RouterProvider router={router} />
    </Suspense>
  );
}
