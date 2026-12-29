import { create } from 'zustand';

/** Whether the server tells this page about new notifications; otherwise the page asks every minute (US-10-12). */
export const useLive = create<{ connected: boolean }>(() => ({ connected: false }));
