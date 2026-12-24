import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach } from 'vitest';

afterEach(cleanup);
// Pages load on demand, which takes a while when every test file runs at once on a busy machine.
configure({ asyncUtilTimeout: 5000 });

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
