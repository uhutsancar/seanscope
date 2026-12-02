import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';
import { MessagePackHubProtocol } from '@microsoft/signalr-protocol-msgpack';
import { useEffect, useRef } from 'react';

const RECONNECT_DELAYS_MS = [0, 1_000, 2_000, 4_000, 8_000];
const RESTART_INTERVAL_MS = 15_000;

type Handlers = Record<string, (payload: unknown) => void>;

/**
 * A signal-only hub connection (account, alerts). The server puts the connection in the user's own group. Messages
 * sent while offline are gone, so `onSync` runs after every (re)connect and the caller refetches from the database.
 */
export function useHubChannel(url: string, handlers: Handlers, onSync: () => void): void {
  const latest = useRef({ handlers, onSync });
  useEffect(() => {
    latest.current = { handlers, onSync };
  });

  useEffect(() => {
    const hub = buildHub(url);
    const sync = () => {
      latest.current.onSync();
    };
    let timer: ReturnType<typeof setTimeout> | null = null;
    let stopped = false;
    const start = () => {
      hub.start().then(sync, () => {
        if (!stopped) timer = setTimeout(start, RESTART_INTERVAL_MS);
      });
    };
    for (const method of Object.keys(latest.current.handlers)) {
      hub.on(method, (payload: unknown) => latest.current.handlers[method]?.(payload));
    }
    hub.onreconnected(sync);
    hub.onclose(() => {
      if (!stopped) timer = setTimeout(start, RESTART_INTERVAL_MS);
    });
    // Deferred one tick: React StrictMode unmounts and remounts at once, and a start cancelled by stop() logs an error.
    timer = setTimeout(start, 0);
    return () => {
      stopped = true;
      if (timer !== null) clearTimeout(timer);
      if (hub.state !== HubConnectionState.Disconnected) void hub.stop();
    };
  }, [url]);
}

function buildHub(url: string): HubConnection {
  return new HubConnectionBuilder()
    .withUrl(url, { transport: HttpTransportType.WebSockets, skipNegotiation: true })
    .withHubProtocol(new MessagePackHubProtocol())
    .withAutomaticReconnect(RECONNECT_DELAYS_MS)
    .configureLogging(LogLevel.Warning)
    .build();
}
