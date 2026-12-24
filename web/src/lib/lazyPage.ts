import { lazy, type ComponentType } from 'react';

/** Loads a page component when it is first opened: `lazyPage(() => import('./pages/x/XPage'), 'XPage')`. */
export function lazyPage<K extends string, P extends object>(load: () => Promise<Record<K, ComponentType<P>>>, name: K) {
  return lazy(async () => ({ default: (await load())[name] }));
}
