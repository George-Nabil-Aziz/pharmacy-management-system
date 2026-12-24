import { Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, NavLink, Outlet } from 'react-router';
import { signOut } from '../auth/actions';
import { chooseTheme } from '../auth/preferences';
import { useActiveBranch, useSession } from '../auth/session';
import { usePreferences, type Theme } from '../stores/preferences';
import { Button } from '../ui/Button';
import { Loading } from '../ui/QueryView';
import { LanguageButton } from './LanguageButton';
import { NAVIGATION } from './navigation';

const THEMES: Theme[] = ['system', 'light', 'dark'];

/** Frame of every page after sign-in: header and the menu entries the user may open. */
export function AppLayout() {
  const { t } = useTranslation('navigation');
  const me = useSession((s) => s.me)!;
  const theme = usePreferences((s) => s.theme);
  const branch = useActiveBranch();
  const items = NAVIGATION.filter((i) => (!i.permission || me.permissions.includes(i.permission)) && (branch || !i.path.includes(':branchId')));

  return (
    <div className="flex min-h-screen flex-col">
      <a href="#content" className="sr-only focus:not-sr-only focus:p-3">
        {t('skip')}
      </a>
      <header className="flex flex-wrap items-center gap-x-4 gap-y-2 border-b border-line bg-surface px-6 py-3">
        <p className="me-auto font-semibold">
          {t('appTitle', { ns: 'common' })}
          {branch && (
            <bdi className="ms-3 font-normal text-muted">
              {branch.name}
            </bdi>
          )}
        </p>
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
        <Link to="/change-password" className="text-accent underline">
          <bdi>{me.fullName}</bdi>
        </Link>
        <Button variant="secondary" onClick={() => void signOut()}>
          {t('signOut')}
        </Button>
      </header>
      <div className="flex flex-1 flex-col md:flex-row">
        <nav aria-label={t('menu')} className="border-line p-3 md:w-56 md:border-e">
          <ul className="flex flex-wrap gap-1 md:flex-col">
            {items.map((item) => (
              <li key={item.path}>
                <NavLink
                  to={item.path.replace(':branchId', branch?.id ?? '')}
                  end={NAVIGATION.some((other) => other !== item && other.path.startsWith(item.path))}
                  className={({ isActive }) => `block rounded-md px-3 py-2 ${isActive ? 'bg-accent-soft font-semibold' : 'hover:bg-accent-soft'}`}
                >
                  {t(item.label)}
                </NavLink>
              </li>
            ))}
          </ul>
        </nav>
        <main id="content" className="min-w-0 flex-1 p-6">
          <Suspense fallback={<Loading />}>{branch ? <Outlet /> : <p>{t('noBranch')}</p>}</Suspense>
        </main>
      </div>
    </div>
  );
}
