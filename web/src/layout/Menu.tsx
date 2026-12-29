import { Fragment, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { NavLink } from 'react-router';
import { holds, useActiveBranch, useSession } from '../auth/session';
import { GROUPS, NAVIGATION, type NavigationItem } from './navigation';

/** The menu entries the user may open, in their groups. On a small screen a button opens them, so that the page comes first. */
export function Menu() {
  const { t } = useTranslation('navigation');
  const permissions = useSession((s) => s.me!.permissions);
  const branch = useActiveBranch();
  const [open, setOpen] = useState(false);
  const close = () => setOpen(false);
  const items = NAVIGATION.filter((i) => (!i.permission || holds(permissions, i.permission)) && (branch || !i.path.includes(':branchId')));
  const groups = GROUPS.map((name) => ({ name, items: items.filter((i) => i.group === name) })).filter((g) => g.items.length > 0);
  return (
    <nav aria-label={t('menu')} className="border-line p-3 md:w-56 md:border-e print:hidden">
      <button type="button" aria-expanded={open} aria-controls="menu-entries" className="w-full rounded-md border border-field-line bg-surface px-3 py-2 text-start font-semibold md:hidden" onClick={() => setOpen(!open)}>
        {t('menu')} <span aria-hidden="true">{open ? '▲' : '▼'}</span>
      </button>
      <div id="menu-entries" className={`${open ? 'mt-2' : 'hidden'} md:mt-0 md:block`}>
        <Entries items={items.filter((i) => !i.group)} onOpen={close} />
        {groups.map((g) => (
          <Fragment key={g.name}>
            <h2 className="mt-4 mb-1 px-3 text-sm text-muted">{t(g.name)}</h2>
            <Entries items={g.items} onOpen={close} />
          </Fragment>
        ))}
      </div>
    </nav>
  );
}

function Entries({ items, onOpen }: { items: NavigationItem[]; onOpen: () => void }) {
  const { t } = useTranslation('navigation');
  const branch = useActiveBranch();
  return (
    <ul className="flex flex-wrap gap-1 md:flex-col">
      {items.map((item) => (
        <li key={item.path}>
          <NavLink
            to={item.path.replace(':branchId', branch?.id ?? '')}
            onClick={onOpen}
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
