import { useEffect, type RefObject } from 'react';

/** What the page and its open dialogs have unsaved. One question asks for all of them, because the router can hold back a navigation only once. */
const work = new Set<RefObject<boolean>>();

export const hasUnsavedWork = () => [...work].some((w) => w.current);

/** Lets the user be asked before a page is left while `unsaved` says so. */
export function useUnsavedWork(unsaved: RefObject<boolean>) {
  useEffect(() => {
    work.add(unsaved);
    return () => void work.delete(unsaved);
  }, [unsaved]);
}
