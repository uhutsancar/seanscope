import { useCallback, useSyncExternalStore } from 'react';
import { apiRequest } from '../api/client';
import { marketConnection, type MarketConnection } from './connection';
import { FrameBatcher, ListenerRegistry } from './listeners';
import { feedFor, providerStatusOf, quoteListSchema, type DataStatus, type Quote } from './messages';

const MAX_IDS_PER_REQUEST = 200;
const STALE_AFTER_MS = 5_000;
const STALE_CHECK_MS = 1_000;
const SNAPSHOT_RETRY_MS = 5_000;
/** Subscribe acks arrive one WebSocket message each; a short window turns a screenful of rows into one request. */
const SNAPSHOT_BATCH_MS = 20;
/** Virtualised rows mount and unmount while scrolling; a short linger keeps that from churning Subscribe calls. */
const RELEASE_LINGER_MS = 2_000;

export interface QuoteView {
  quote: Quote | null;
  status: DataStatus;
}

interface Hold {
  market: string;
  count: number;
  release: () => void;
  lingering: ReturnType<typeof setTimeout> | null;
}

const EMPTY: QuoteView = { quote: null, status: 'none' };

/**
 * Latest quote per instrument, outside React. Rows read it through useSyncExternalStore; changes are announced at
 * most once per animation frame. HTTP snapshots and live messages merge by seq, so an older one never wins.
 */
export class QuoteStore {
  private readonly quotes = new Map<string, Quote>();
  private readonly receivedAt = new Map<string, number>();
  private readonly views = new Map<string, QuoteView>();
  private readonly holds = new Map<string, Hold>();
  private readonly listeners = new ListenerRegistry<undefined>();
  private readonly batcher = new FrameBatcher((ids) => {
    for (const id of ids) this.listeners.emit(id, undefined);
  });
  private readonly wanted = new Set<string>();
  private fetchQueued = false;
  private staleTimer: ReturnType<typeof setInterval> | null = null;

  constructor(private readonly connection: MarketConnection) {
    connection.onResync(() => {
      this.requestSnapshots([...this.holds.keys()]);
    });
    connection.subscribeState(() => {
      this.refreshAll();
    });
  }

  subscribe(instrumentId: string, market: string, listener: () => void): () => void {
    this.hold(instrumentId, market);
    const remove = this.listeners.add(instrumentId, listener);
    return () => {
      remove();
      this.unhold(instrumentId);
    };
  }

  getView(instrumentId: string): QuoteView {
    return this.views.get(instrumentId) ?? EMPTY;
  }

  private hold(instrumentId: string, market: string): void {
    const existing = this.holds.get(instrumentId);
    if (existing) {
      existing.count++;
      if (existing.lingering !== null) clearTimeout(existing.lingering);
      existing.lingering = null;
      return;
    }
    const retained = this.connection.retain({ instrumentId, channel: 'quote' });
    const stopListening = this.connection.quotes.add(instrumentId, (quote) => {
      this.apply(quote);
    });
    this.holds.set(instrumentId, {
      market,
      count: 1,
      lingering: null,
      release: () => {
        stopListening();
        retained.release();
      },
    });
    void retained.ready.then(() => {
      if (this.holds.has(instrumentId)) this.requestSnapshots([instrumentId]);
    });
    this.staleTimer ??= setInterval(() => {
      this.refreshAll();
    }, STALE_CHECK_MS);
  }

  private unhold(instrumentId: string): void {
    const hold = this.holds.get(instrumentId);
    if (!hold) return;
    hold.count--;
    if (hold.count > 0) return;
    hold.lingering = setTimeout(() => {
      if (hold.count > 0) return;
      hold.release();
      this.holds.delete(instrumentId);
      this.quotes.delete(instrumentId);
      this.receivedAt.delete(instrumentId);
      this.views.delete(instrumentId);
      if (this.holds.size === 0 && this.staleTimer !== null) {
        clearInterval(this.staleTimer);
        this.staleTimer = null;
      }
    }, RELEASE_LINGER_MS);
  }

  private apply(quote: Quote): void {
    const id = quote.instrumentId;
    if (!this.holds.has(id)) return;
    const current = this.quotes.get(id);
    if (current && quote.seq < current.seq) return;
    if (current?.seq === quote.seq && current.status === quote.status) return;
    this.quotes.set(id, quote);
    this.receivedAt.set(id, performance.now());
    this.refresh(id);
  }

  private refreshAll(): void {
    for (const id of this.holds.keys()) this.refresh(id);
  }

  private refresh(id: string): void {
    const hold = this.holds.get(id);
    const quote = this.quotes.get(id) ?? null;
    if (!hold || !quote) return;
    const status = this.statusOf(quote, hold.market, this.receivedAt.get(id) ?? 0);
    const view = this.views.get(id);
    if (view?.quote === quote && view.status === status) return;
    this.views.set(id, { quote, status });
    this.batcher.schedule(id);
  }

  private statusOf(quote: Quote, market: string, receivedAt: number): DataStatus {
    if (this.connection.getState() === 'disconnected') return 'disconnected';
    const feed = feedFor(this.connection.getFeedStatuses(), market);
    if (feed?.status === 'disconnected') return 'disconnected';
    const provider = providerStatusOf(feed);
    if (provider) return provider;
    if (quote.status === 'live_limit') return 'live_limit';
    if (feed && !feed.openMarkets.includes(market)) return 'closed';
    // Periodic BIST snapshots are minutes apart by design; "stale" is for streams.
    const periodic = feed?.feed === 'apinoktam-snapshot';
    if (quote.status === 'live' && !periodic && performance.now() - receivedAt > STALE_AFTER_MS)
      return 'stale';
    return quote.status;
  }

  private requestSnapshots(ids: string[]): void {
    for (const id of ids) this.wanted.add(id);
    if (this.fetchQueued) return;
    this.fetchQueued = true;
    setTimeout(() => {
      this.fetchQueued = false;
      const batch = [...this.wanted];
      this.wanted.clear();
      for (let start = 0; start < batch.length; start += MAX_IDS_PER_REQUEST) {
        void this.fetchSnapshot(batch.slice(start, start + MAX_IDS_PER_REQUEST));
      }
    }, SNAPSHOT_BATCH_MS);
  }

  private async fetchSnapshot(ids: string[]): Promise<void> {
    try {
      const quotes = await apiRequest(`/api/quotes?ids=${ids.join(',')}`, quoteListSchema);
      for (const quote of quotes) this.apply(quote);
    } catch {
      setTimeout(() => {
        this.requestSnapshots(ids.filter((id) => this.holds.has(id)));
      }, SNAPSHOT_RETRY_MS);
    }
  }
}

export const quoteStore = new QuoteStore(marketConnection);

/** The instrument's latest quote and display status; holding it keeps the live subscription open. */
export function useLiveQuote(instrumentId: string, market: string): QuoteView {
  const subscribe = useCallback(
    (listener: () => void) => quoteStore.subscribe(instrumentId, market, listener),
    [instrumentId, market],
  );
  const getSnapshot = useCallback(() => quoteStore.getView(instrumentId), [instrumentId]);
  return useSyncExternalStore(subscribe, getSnapshot);
}
