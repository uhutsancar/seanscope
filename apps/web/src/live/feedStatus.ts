import { useEffect, useSyncExternalStore } from 'react';
import { marketConnection, type ConnectionState } from './connection';
import { feedFor, providerStatusOf, surfaceLabel, type DataStatus, type FeedStatus } from './messages';

export const CONNECTION_LABELS: Record<ConnectionState, string> = {
  connecting: 'Bağlanıyor',
  connected: 'Bağlı',
  reconnecting: 'Yeniden bağlanıyor',
  disconnected: 'Bağlantı koptu',
};

export function useConnectionState(): ConnectionState {
  return useSyncExternalStore(marketConnection.subscribeState, marketConnection.getState);
}

/** Keeps the app's single market connection open while the signed-in terminal is mounted. */
// plan-06 §4: a tab back from the background may hold a quietly stale chart even though the socket looks open.
const BACKGROUND_RESYNC_MS = 30_000;

export function useMarketConnection(): void {
  useEffect(() => marketConnection.acquire(), []);
  useEffect(() => {
    let hiddenAt: number | null = null;
    const onVisibility = () => {
      if (document.visibilityState === 'hidden') {
        hiddenAt = Date.now();
        return;
      }
      if (hiddenAt !== null && Date.now() - hiddenAt >= BACKGROUND_RESYNC_MS) marketConnection.resync();
      hiddenAt = null;
    };
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, []);
}

export function feedSurfaceStatus(
  connection: ConnectionState,
  feed: FeedStatus | null,
  market: string | undefined,
): DataStatus {
  if (connection === 'disconnected' || feed?.status === 'disconnected') return 'disconnected';
  if (connection !== 'connected') return 'stale';
  if (!feed) return 'none';
  const provider = providerStatusOf(feed);
  if (provider) return provider;
  if (feed.status === 'closed' || (market !== undefined && !feed.openMarkets.includes(market)))
    return 'closed';
  return feed.status;
}

export interface FeedSurface {
  status: DataStatus;
  label: string;
  feed: FeedStatus | null;
}

/** The feed serving a market (or the first one), as a stable snapshot. */
export function useMarketFeed(market?: string): FeedStatus | null {
  const feeds = useSyncExternalStore(marketConnection.subscribeState, marketConnection.getFeedStatuses);
  return feedFor(feeds, market);
}

/** A surface's source and state in words (plan-00 §11), for one market or the first feed. */
export function useFeedSurface(market?: string): FeedSurface {
  const connection = useConnectionState();
  const feed = useMarketFeed(market);
  const status = feedSurfaceStatus(connection, feed, market);
  return { status, label: surfaceLabel(feed?.feed, status, feed?.reason), feed };
}
