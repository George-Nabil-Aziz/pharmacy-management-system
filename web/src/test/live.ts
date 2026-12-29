import { vi } from 'vitest';

type Handler = (payload: never) => void;

/** One line that a page opened. The test decides what the server does with it. */
export class StubLine {
  handlers: Record<string, Handler> = {};
  closed = () => {};
  stop = vi.fn(async () => this.closed());
  private answer = { resolve: () => {}, reject: () => {} };
  private started = new Promise<void>((resolve, reject) => (this.answer = { resolve, reject }));
  on(name: string, handler: Handler) {
    this.handlers[name] = handler;
  }
  onclose(handler: () => void) {
    this.closed = handler;
  }
  start = () => this.started;
  accept = () => {
    this.answer.resolve();
    this.send('ready', {});
  };
  refuse = () => this.answer.reject();
  send = (name: string, payload: unknown) => this.handlers[name](payload as never);
}

/** The lines of the current test, in the order in which they were opened. Nobody accepts them unless the test does, so other tests see a page that asks every minute. */
export const live = { lines: [] as StubLine[] };
