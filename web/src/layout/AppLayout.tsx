import { Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Outlet, ScrollRestoration } from 'react-router';
import { signOut } from '../auth/actions';
import { chooseTheme } from '../auth/preferences';
import { useActiveBranch, useCan, useSession } from '../auth/session';
import { usePreferences, type Theme } from '../stores/preferences';
import { Button } from '../ui/Button';
import { Loading } from '../ui/QueryView';
import { UnsavedQuestion } from '../ui/UnsavedWarning';
import { LanguageButton } from './LanguageButton';
import { Menu } from './Menu';
import { NotificationBell } from './NotificationBell';

const THEMES: Theme[] = ['system', 'light', 'dark'];

/** Frame of every page after sign-in: header and the menu entries the user may open. */
export function AppLayout() {
  const { t } = useTranslation('navigation');
  const me = useSession((s) => s.me)!;
  const theme = usePreferences((s) => s.theme);
  const branch = useActiveBranch();
  const canReadNotifications = useCan('notifications.read');

  return (
    <div className="flex min-h-screen flex-col print:block print:min-h-0">
      <ScrollRestoration /> {/* a new page starts at its top; going back returns to the place in the list */}
      <a href="#content" className="sr-only focus:not-sr-only focus:p-3">
        {t('skip')}
      </a>
      <header className="flex flex-wrap items-center gap-x-4 gap-y-2 border-b border-line bg-surface px-6 py-3 print:hidden">
        <p className="me-auto font-semibold">
          {t('appTitle', { ns: 'common' })}
          {branch && (
            <span className="ms-3 font-normal text-muted">
              <bdi>{branch.name}</bdi>
            </span>
          )}
        </p>
        {canReadNotifications && <NotificationBell />}
        <label className="flex items-center gap-2">
          <span className="text-muted">{t('theme')}</span>
          <select value={theme} onChange={(e) => chooseTheme(e.target.value as Theme)} className="rounded-md border border-field-line bg-surface px-2 py-1">
            {THEMES.map((value) => (
              <option key={value} value={value}>
                {t(`themes.${value}`)}
              </option>
            ))}
          </select>
        </label>
        <LanguageButton />
        <Link to="/settings/account" aria-label={t('accountOf', { name: me.fullName })} className="text-accent underline">
          <bdi>{me.fullName}</bdi>
        </Link>
        <Button variant="secondary" onClick={() => void signOut()}>
          {t('signOut')}
        </Button>
      </header>
      <div className="flex flex-1 flex-col md:flex-row">
        <Menu />
        <main id="content" className="min-w-0 flex-1 p-6 print:p-0">
          <Suspense fallback={<Loading />}>{branch ? <Outlet /> : <p>{t('noBranch')}</p>}</Suspense>
        </main>
      </div>
      <UnsavedQuestion />
    </div>
  );
}
