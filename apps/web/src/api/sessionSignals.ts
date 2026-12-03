/**
 * How the transport layer (the HTTP client, the hub connections) tells the session module that the session may
 * have ended. auth/session.ts installs the handlers, so live code raises these without depending on React Query
 * or the router.
 */
export interface SessionSignalHandlers {
  /** A request of the current session was answered 401: the server no longer knows the session. */
  unauthorized: () => void;
  /** A live connection dropped or could not open; a session ended elsewhere would explain it, so ask. */
  connectionLost: () => void;
}

let handlers: SessionSignalHandlers | null = null;

export function setSessionSignalHandlers(next: SessionSignalHandlers | null): void {
  handlers = next;
}

export function signalUnauthorized(): void {
  handlers?.unauthorized();
}

export function signalConnectionLost(): void {
  handlers?.connectionLost();
}
