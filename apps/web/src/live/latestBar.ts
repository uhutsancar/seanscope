import { useEffect, useState, useSyncExternalStore } from 'react';
import { BarFeed, type BarSink } from './barFeed';
import { liveBarSource } from './barSource';
import { FrameBatcher } from './listeners';
import type { Bar } from './messages';

/** Keeps only the newest bar of a feed, outside React; readers are told at most once per frame. */
class LatestBarStore implements BarSink {
  private bar: Bar | null = null;
  private readonly listeners = new Set<() => void>();
  private readonly batcher = new FrameBatcher(() => {
    for (const listener of this.listeners) listener();
  });

  readonly subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  readonly get = () => this.bar;

  setData(bars: readonly Bar[]): void {
    this.set(bars.at(-1) ?? null);
  }

  update(bar: Bar, historical: boolean): void {
    if (!historical) this.set(bar);
  }

  private set(bar: Bar | null): void {
    if (bar === this.bar) return;
    this.bar = bar;
    this.batcher.schedule('bar');
  }
}

/** The newest bar of one instrument and interval, merged with the same history + live rules as a chart. */
export function useLatestBar(instrumentId: string | null, interval: string): Bar | null {
  const [store] = useState(() => new LatestBarStore());
  useEffect(() => {
    const feed = new BarFeed(liveBarSource, store, undefined, 1);
    feed.show(instrumentId, interval);
    return () => {
      feed.dispose();
    };
  }, [store, instrumentId, interval]);
  return useSyncExternalStore(store.subscribe, store.get);
}
