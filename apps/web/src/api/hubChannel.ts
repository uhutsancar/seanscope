import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';
import { MessagePackHubProtocol } from '@microsoft/signalr-protocol-msgpack';
import { useEffect, useRef } from 'react';
import { reconnectPolicy, restartDelay } from '../live/backoff';
import { signalConnectionLost } from './sessionSignals';

type Handlers = Record<string, (payload: unknown) => void>;

/**
 * A signal-only hub connection (account, alerts). The server puts the connection in the user's own group. Messages
 * sent while offline are gone, so `onSync` runs after every (re)connect and the caller refetches from the database.
 * A drop or a failed start may mean the session ended elsewhere (the server closes such connections, and a browser
 * WebSocket never shows the 401 that refuses the next one), so each asks the session module to check.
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
    const retry = () => {
      if (stopped) return;
      signalConnectionLost();
      timer = setTimeout(start, restartDelay());
    };
    const start = () => {
      hub.start().then(sync, retry);
    };
    for (const method of Object.keys(latest.current.handlers)) {
      hub.on(method, (payload: unknown) => latest.current.handlers[method]?.(payload));
    }
    hub.onreconnecting(() => {
      if (!stopped) signalConnectionLost();
    });
    hub.onreconnected(sync);
    hub.onclose(retry);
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
    .withAutomaticReconnect(reconnectPolicy())
    .configureLogging(LogLevel.Warning)
    .build();
}
