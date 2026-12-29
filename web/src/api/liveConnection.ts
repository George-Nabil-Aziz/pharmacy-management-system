import type { HubConnection } from '@microsoft/signalr';
import { refreshAccessToken, useSession } from '../auth/session';

/** Renewed when it ends within this time, because the server closes a line together with its token. */
const RENEW_BEFORE = 60_000;

/** The end of a JWT in milliseconds; 0 when it cannot be read. */
function endOf(token: string): number {
  try {
    return (JSON.parse(atob(token.split('.')[1].replaceAll('-', '+').replaceAll('_', '/'))) as { exp: number }).exp * 1000;
  } catch {
    return 0;
  }
}

async function currentToken(): Promise<string> {
  const token = useSession.getState().accessToken;
  if (token && endOf(token) > Date.now() + RENEW_BEFORE) return token;
  return (await refreshAccessToken()) ?? ''; // without one the server refuses, and the next ordinary request ends the session here
}

/** A line for messages from the server, not connected yet (US-10-12). The library is loaded after the page, because no page waits for it. */
export async function createLiveConnection(): Promise<HubConnection> {
  const { HttpTransportType, HubConnectionBuilder, LogLevel } = await import('@microsoft/signalr');
  return new HubConnectionBuilder()
    .withUrl('/hubs/notifications', { transport: HttpTransportType.WebSockets, skipNegotiation: true, accessTokenFactory: currentToken })
    .configureLogging(LogLevel.None) // it would write the address with the access token into the console
    .build();
}
