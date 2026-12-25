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
