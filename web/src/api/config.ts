export const API_BASE_URL: string = import.meta.env.VITE_API_BASE_URL ?? '/api/v1';

/** Needed by the endpoints that work with the refresh cookie: a page of another site cannot send it (ADR-005 §4.4). */
export const FROM_APP = { 'X-Requested-With': 'XMLHttpRequest' };
