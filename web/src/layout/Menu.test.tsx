import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { beforeEach, expect, it } from 'vitest';
import i18n from '../i18n';
import { useSession, type Me } from '../auth/session';
import { Menu } from './Menu';

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useSession.setState({ me: { permissions: ['catalog.medicines.read'], branches: [{ id: 'b1', name: 'Main', isDefault: true }] } as unknown as Me });
});

// US-09-19, US-10-05, US-03-16, US-07-16: the page lists the files of all four
it.each([
  ['reports.export', true],
  ['audit.logs.export', true],
  ['catalog.medicines.export', true],
  ['patients.data.export', true],
  ['catalog.medicines.read', false],
])('shows the own files with %s: %s', (permission, shown) => {
  useSession.setState({ me: { permissions: [permission], branches: [] } as unknown as Me });
  render(
    <MemoryRouter>
      <Menu />
    </MemoryRouter>,
  );
  expect(screen.queryAllByRole('link', { name: 'My files' })).toHaveLength(shown ? 1 : 0);
});

// On a phone the whole menu would fill the screen before the page begins. Wide screens ignore the button (md: classes).
it('opens and closes on a small screen', async () => {
  render(
    <MemoryRouter>
      <Menu />
    </MemoryRouter>,
  );
  const toggle = screen.getByRole('button', { name: 'Main menu' });
  expect(toggle).toHaveAttribute('aria-expanded', 'false');
  await userEvent.click(toggle);
  expect(toggle).toHaveAttribute('aria-expanded', 'true');
  await userEvent.click(screen.getByRole('link', { name: 'Medicines' }));
  expect(toggle).toHaveAttribute('aria-expanded', 'false');
});
