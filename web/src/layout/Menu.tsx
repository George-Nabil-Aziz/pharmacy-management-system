import { Fragment, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { NavLink, useLocation } from 'react-router';
import { useActiveBranch, useSession } from '../auth/session';
import { Button } from '../ui/Button';
import { GROUPS, NAVIGATION, type NavigationItem } from './navigation';

/** The menu entries the user may open, in their groups. On a phone they would fill the whole screen, so a button opens them there. */
export function Menu() {
  const { t } = useTranslation('navigation');
  const permissions = useSession((s) => s.me!.permissions);
  const branch = useActiveBranch();
  const items = NAVIGATION.filter((i) => (!i.permission || permissions.includes(i.permission)) && (branch || !i.path.includes(':branchId')));
  const groups = GROUPS.map((name) => ({ name, items: items.filter((i) => i.group === name) })).filter((g) => g.items.length > 0);
  const id = useId();
  const { pathname } = useLocation();
  const [openedOn, setOpenedOn] = useState<string | null>(null); // the page it was opened on: choosing another one closes it
  const open = openedOn === pathname;
  return (
    <nav aria-label={t('menu')} className="border-b border-line p-3 md:w-56 md:border-e md:border-b-0 print:hidden">
      <div className="md:hidden">
        <Button variant="secondary" aria-expanded={open} aria-controls={id} onClick={() => setOpenedOn(open ? null : pathname)}>
          {t('menu')}
        </Button>
      </div>
      <div id={id} className={open ? 'mt-3 md:mt-0' : 'max-md:hidden'}>
        <Entries items={items.filter((i) => !i.group)} />
        {groups.map((g) => (
          <Fragment key={g.name}>
            <h2 className="mt-4 mb-1 px-3 text-sm text-muted">{t(g.name)}</h2>
            <Entries items={g.items} />
          </Fragment>
        ))}
      </div>
    </nav>
  );
}

function Entries({ items }: { items: NavigationItem[] }) {
  const { t } = useTranslation('navigation');
  const branch = useActiveBranch();
  return (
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
  );
}
