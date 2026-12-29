import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach, vi } from 'vitest';
import i18n, { NAMESPACES } from './i18n';
import { live, StubLine } from './test/live';

vi.mock('./api/liveConnection', () => ({
  createLiveConnection: async () => {
    const line = new StubLine();
    live.lines.push(line);
    return line;
  },
}));

afterEach(() => {
  cleanup();
  live.lines = [];
});
// All texts in both languages, so that a test need not wait for them. locales.test.ts checks that every component names what it uses.
await i18n.changeLanguage('en');
await i18n.loadNamespaces(NAMESPACES);
await i18n.changeLanguage('ar');

// jsdom has no modal dialogs yet; this is what the pages rely on.
HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) {
  this.setAttribute('open', '');
};
HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) {
  if (!this.hasAttribute('open')) return;
  this.removeAttribute('open');
  setTimeout(() => this.dispatchEvent(new Event('close')));
};

// Upper limits only: a busy computer needs longer than the default second, and a passing test never waits this long.
configure({ asyncUtilTimeout: 10_000 });
