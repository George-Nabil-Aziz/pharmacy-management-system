import { API_BASE_URL } from './config';
import { readAnswer, withAccessToken } from './client';

/**
 * Reads a private file. It has no address a browser could open on its own: every request carries the access token. With a
 * body the file is asked for with POST, as exports are.
 */
export async function apiFetchBlob(path: string, body?: unknown): Promise<Blob> {
  return (await requestFile(path, body)).blob();
}

/** Asks for a file that is made at once when it is small; null when a job makes it (202) and it will be on the page of the user's files. */
export async function apiExport(path: string): Promise<Blob | null> {
  const response = await requestFile(path, {});
  return response.status === 202 ? null : response.blob();
}

async function requestFile(path: string, body?: unknown): Promise<Response> {
  const send = body === undefined ? {} : { method: 'POST', body: JSON.stringify(body) };
  const response = await withAccessToken((accessToken) =>
    fetch(`${API_BASE_URL}${path}`, {
      ...send,
      headers: { 'Accept-Language': document.documentElement.lang, ...(body === undefined ? {} : { 'Content-Type': 'application/json' }), ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}) },
      credentials: 'include',
      cache: 'no-store',
    }),
  );
  return response.ok ? response : readAnswer<never>(response.status, await response.text());
}

interface UploadOptions {
  /** Other fields of the form. */
  fields?: Record<string, string>;
  /** Keep the same key when repeating an upload, so it can never happen twice. */
  idempotencyKey?: string;
}

/** Sends one file as the form field `file`. `onProgress` gets the part that was sent, from 0 to 1; `fetch` cannot tell it. */
export async function apiUpload<T>(path: string, file: File, onProgress: (sent: number) => void, { fields = {}, idempotencyKey }: UploadOptions = {}): Promise<T> {
  const body = new FormData();
  body.append('file', file);
  for (const [name, value] of Object.entries(fields)) body.append(name, value);
  const { status, text } = await withAccessToken(
    (accessToken) =>
      new Promise<{ status: number; text: string }>((resolve, reject) => {
        const request = new XMLHttpRequest();
        request.open('POST', `${API_BASE_URL}${path}`);
        request.setRequestHeader('Accept', 'application/json, application/problem+json');
        request.setRequestHeader('Accept-Language', document.documentElement.lang);
        if (idempotencyKey) request.setRequestHeader('Idempotency-Key', idempotencyKey);
        if (accessToken) request.setRequestHeader('Authorization', `Bearer ${accessToken}`);
        request.upload.onprogress = (e) => e.lengthComputable && onProgress(e.loaded / e.total);
        request.onload = () => resolve({ status: request.status, text: request.responseText });
        request.onerror = () => reject(new Error('The upload was interrupted.'));
        request.send(body);
      }),
  );
  return readAnswer<T>(status, text);
}
