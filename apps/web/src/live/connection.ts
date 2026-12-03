import {
  HttpTransportType,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';
import { MessagePackHubProtocol } from '@microsoft/signalr-protocol-msgpack';
import { signalConnectionLost } from '../api/sessionSignals';
import { notify } from '../notices/noticeStore';
import { reconnectPolicy, restartDelay } from './backoff';
import { ListenerRegistry } from './listeners';
import {
  barSchema,
  feedStatusSchema,
  quoteSchema,
  type Bar,
  type FeedStatuses,
  type Quote,
} from './messages';

const HUB_URL = '/hubs/market';

/** The server's code when this account already holds its limit of live connections (one per tab). */
const CONNECTION_LIMIT_CODE = 'connection_limit_reached';

export const CONNECTION_LIMIT_MESSAGE =
  'Bu hesapla açık canlı bağlantı sınırına ulaşıldı; bu sekmede fiyatlar güncellenmiyor. Başka bir sekmeyi kapatıp sayfayı yenile.';

const isConnectionLimit = (error: Error | undefined) =>
  error?.message.includes(CONNECTION_LIMIT_CODE) ?? false;

export type ConnectionState = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

export type Subscription =
  { instrumentId: string; channel: 'quote' } | { instrumentId: string; channel: 'bar'; interval: string };

/** subscribed: the server confirmed; offline: no connection yet (a resync follows once it is up). */
export type SubscribeOutcome = 'subscribed' | 'offline' | 'rejected';

export interface BarUpdate {
  bar: Bar;
  revised: boolean;
}

export interface Retained {
  ready: Promise<SubscribeOutcome>;
  release: () => void;
}

interface Entry {
  sub: Subscription;
  count: number;
  epoch: number;
  subscribing: Promise<SubscribeOutcome> | null;
}

export const barKey = (instrumentId: string, interval: string) => `${instrumentId}:${interval}`;
const entryKey = (sub: Subscription) =>
  sub.channel === 'quote' ? `q:${sub.instrumentId}` : `b:${barKey(sub.instrumentId, sub.interval)}`;

/**
 * The app's one SignalR connection. Subscriptions are reference-counted: two panels on the same symbol
 * send one Subscribe, the last one to leave sends Unsubscribe. After a reconnect every subscription is sent again
 * and resync listeners fetch fresh HTTP snapshots. A drop or a failed start asks the session module to check the
 * session: one ended elsewhere signs the tab out, which releases the connection instead of retrying forever.
 */
export class MarketConnection {
  readonly quotes = new ListenerRegistry<Quote>();
  readonly bars = new ListenerRegistry<BarUpdate>();
  private readonly resyncListeners = new Set<() => void>();
  private readonly stateListeners = new Set<() => void>();
  private readonly entries = new Map<string, Entry>();
  private hub: HubConnection | null = null;
  private state: ConnectionState = 'connecting';
  private feeds: FeedStatuses = new Map();
  private holders = 0;
  private epoch = 0;
  private settling: Promise<boolean> | null = null;
  private settleReconnect: ((online: boolean) => void) | null = null;
  private restartTimer: ReturnType<typeof setTimeout> | null = null;
  /** Panels mount (and subscribe) before the terminal opens the connection: they wait for its first attempt. */
  private readonly firstAttempt: Promise<boolean>;
  private settleFirstAttempt: (online: boolean) => void = () => undefined;
  private attempted = false;
  /** A subscriber was served while offline (snapshot without pushes), so the next connect must resync. */
  private servedOffline = false;
  /** The server refused this tab for the per-user connection limit: retrying would only be refused again. */
  private limited = false;

  constructor(private readonly createHub: () => HubConnection = buildHub) {
    this.firstAttempt = new Promise((resolve) => (this.settleFirstAttempt = resolve));
  }

  getState = (): ConnectionState => this.state;

  /** Replaced, never mutated, so it is a stable snapshot for useSyncExternalStore. */
  getFeedStatuses = (): FeedStatuses => this.feeds;

  /** For useSyncExternalStore: connection state and feed status are rare, whole-app UI facts. */
  subscribeState = (listener: () => void): (() => void) => {
    this.stateListeners.add(listener);
    return () => this.stateListeners.delete(listener);
  };

  /** Snapshots from the local backend for every open chart; never a provider request. */
  resync(): void {
    if (this.state === 'connected') this.emitResync();
  }

  onResync(listener: () => void): () => void {
    this.resyncListeners.add(listener);
    return () => this.resyncListeners.delete(listener);
  }

  /** Held by the signed-in terminal; the connection closes shortly after the last holder lets go. */
  acquire(): () => void {
    this.holders++;
    if (this.holders === 1) void this.connect();
    let released = false;
    return () => {
      if (released) return;
      released = true;
      this.holders--;
      // Deferred so a remount in the same tick (React StrictMode, route change) keeps the connection.
      setTimeout(() => {
        if (this.holders === 0) void this.disconnect();
      }, 0);
    };
  }

  retain(sub: Subscription): Retained {
    const key = entryKey(sub);
    let entry = this.entries.get(key);
    if (!entry) {
      entry = { sub, count: 0, epoch: -1, subscribing: null };
      this.entries.set(key, entry);
    }
    const held = entry;
    held.count++;
    let released = false;
    const ready = this.whenSettled().then((online) => {
      if (online && held.count > 0) return this.ensureSubscribed(held);
      this.servedOffline = true;
      return 'offline' as const;
    });
    return {
      ready,
      release: () => {
        if (released) return;
        released = true;
        this.releaseEntry(key, held);
      },
    };
  }

  private whenSettled(): Promise<boolean> {
    if (this.settling) return this.settling;
    if (!this.attempted) return this.firstAttempt;
    return Promise.resolve(this.hub?.state === HubConnectionState.Connected);
  }

  private ensureSubscribed(entry: Entry): Promise<SubscribeOutcome> {
    const hub = this.hub;
    if (hub?.state !== HubConnectionState.Connected) return Promise.resolve('offline');
    if (entry.epoch !== this.epoch || !entry.subscribing) {
      entry.epoch = this.epoch;
      const interval = entry.sub.channel === 'bar' ? entry.sub.interval : null;
      entry.subscribing = hub.invoke('Subscribe', entry.sub.instrumentId, [entry.sub.channel], interval).then(
        () => 'subscribed' as const,
        // A HubException (limit, unknown instrument) reaches the client as an error carrying its message.
        () => (hub.state === HubConnectionState.Connected ? ('rejected' as const) : ('offline' as const)),
      );
    }
    return entry.subscribing;
  }

  private releaseEntry(key: string, entry: Entry): void {
    entry.count--;
    if (entry.count > 0) return;
    this.entries.delete(key);
    const hub = this.hub;
    if (hub?.state !== HubConnectionState.Connected || entry.epoch !== this.epoch) return;
    const interval = entry.sub.channel === 'bar' ? entry.sub.interval : null;
    hub.invoke('Unsubscribe', entry.sub.instrumentId, [entry.sub.channel], interval).catch(() => {
      // Only fails when the connection is going away, and the server drops a closed connection's groups itself.
      this.entries.delete(key);
    });
  }

  private async connect(): Promise<void> {
    this.clearRestart();
    if (this.limited) return;
    this.hub ??= this.attach(this.createHub());
    if (this.hub.state !== HubConnectionState.Disconnected) return;
    const hadConnected = this.epoch > 0;
    this.setState(hadConnected ? 'reconnecting' : 'connecting');
    const start = this.hub.start().then(
      () => true,
      () => false,
    );
    this.settling = start;
    const online = await start;
    this.settling = null;
    this.attempted = true;
    this.settleFirstAttempt(online);
    if (this.holders === 0) {
      await this.hub.stop();
      return;
    }
    if (!online) {
      this.setState('disconnected');
      signalConnectionLost();
      this.scheduleRestart();
      return;
    }
    await this.onConnected(hadConnected || this.servedOffline);
  }

  private async disconnect(): Promise<void> {
    this.clearRestart();
    this.limited = false;
    await this.hub?.stop();
  }

  private attach(hub: HubConnection): HubConnection {
    hub.on('quote', (raw: unknown) => {
      const quote = quoteSchema.safeParse(raw);
      if (quote.success) this.quotes.emit(quote.data.instrumentId, quote.data);
    });
    const onBar = (revised: boolean) => (raw: unknown) => {
      const bar = barSchema.safeParse(raw);
      if (bar.success)
        this.bars.emit(barKey(bar.data.instrumentId, bar.data.interval), { bar: bar.data, revised });
    };
    hub.on('bar', onBar(false));
    hub.on('barRevised', onBar(true));
    hub.on('status', (raw: unknown) => {
      const status = feedStatusSchema.safeParse(raw);
      if (!status.success) return;
      this.feeds = new Map(this.feeds).set(status.data.feed, status.data);
      this.notifyState();
    });
    hub.on('resync', () => {
      this.emitResync();
    });
    hub.onreconnecting((error) => {
      if (isConnectionLimit(error)) {
        this.limited = true;
        void hub.stop();
      } else {
        signalConnectionLost();
      }
      let settle: (online: boolean) => void = () => undefined;
      this.settling = new Promise((resolve) => (settle = resolve));
      this.settleReconnect = settle;
      this.setState('reconnecting');
    });
    hub.onreconnected(() => {
      this.finishReconnect(true);
      void this.onConnected(true);
    });
    hub.onclose((error) => {
      this.finishReconnect(false);
      if (this.holders === 0) return;
      this.setState('disconnected');
      if (this.limited || isConnectionLimit(error)) {
        this.limited = true;
        notify('warning', CONNECTION_LIMIT_MESSAGE);
        return;
      }
      signalConnectionLost();
      this.scheduleRestart();
    });
    return hub;
  }

  private finishReconnect(online: boolean): void {
    this.settleReconnect?.(online);
    this.settleReconnect = null;
    this.settling = null;
  }

  private async onConnected(resync: boolean): Promise<void> {
    this.epoch++;
    this.servedOffline = false;
    this.setState('connected');
    await Promise.all([...this.entries.values()].map((entry) => this.ensureSubscribed(entry)));
    if (resync) this.emitResync();
  }

  private emitResync(): void {
    for (const listener of this.resyncListeners) listener();
  }

  private scheduleRestart(): void {
    this.clearRestart();
    this.restartTimer = setTimeout(() => void this.connect(), restartDelay());
  }

  private clearRestart(): void {
    if (this.restartTimer !== null) clearTimeout(this.restartTimer);
    this.restartTimer = null;
  }

  private setState(state: ConnectionState): void {
    if (this.state === state) return;
    this.state = state;
    this.notifyState();
  }

  private notifyState(): void {
    for (const listener of this.stateListeners) listener();
  }
}

function buildHub(): HubConnection {
  return new HubConnectionBuilder()
    .withUrl(HUB_URL, { transport: HttpTransportType.WebSockets, skipNegotiation: true })
    .withHubProtocol(new MessagePackHubProtocol())
    .withAutomaticReconnect(reconnectPolicy())
    .configureLogging(LogLevel.Warning)
    .build();
}

export const marketConnection = new MarketConnection();
