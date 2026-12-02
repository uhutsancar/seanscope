import { describe, expect, it } from 'vitest';
import { BarFeed, MAX_BUFFERED, type BarGap, type BarSink, type BarSource } from './barFeed';
import type { BarUpdate, SubscribeOutcome } from './connection';
import type { Bar, BarPage } from './messages';

const A = 'aaaaaaaa-0000-0000-0000-000000000001';
const B = 'bbbbbbbb-0000-0000-0000-000000000002';

function bar(instrumentId: string, time: number, seq: number, close = '10'): Bar {
  return {
    instrumentId,
    feed: 'synthetic',
    interval: '5m',
    time,
    open: '10',
    high: close,
    low: '10',
    close,
    volume: '1',
    isFinal: false,
    revision: 0,
    seq,
  };
}

const page = (bars: Bar[], asOfSeq: number, nextBefore: string | null = null): BarPage => ({
  bars,
  nextBefore,
  feed: 'synthetic',
  asOfSeq,
});

interface PendingFetch {
  instrumentId: string;
  before: string | null;
  limit: number | null;
  signal: AbortSignal;
  resolve: (page: BarPage) => void;
}

/** A hand-driven source: every request and listener stays reachable, including stale ones. */
function fakeSource() {
  const fetches: PendingFetch[] = [];
  const listeners: { instrumentId: string; listener: (update: BarUpdate) => void; active: boolean }[] = [];
  const resyncs = new Set<() => void>();
  const events: string[] = [];
  const source: BarSource = {
    retain: (instrumentId) => {
      events.push(`subscribe ${instrumentId}`);
      return {
        ready: Promise.resolve<SubscribeOutcome>('subscribed'),
        release: () => events.push(`unsubscribe ${instrumentId}`),
      };
    },
    listen: (instrumentId, _interval, listener) => {
      const entry = { instrumentId, listener, active: true };
      listeners.push(entry);
      return () => {
        entry.active = false;
      };
    },
    onResync: (listener) => {
      resyncs.add(listener);
      return () => resyncs.delete(listener);
    },
    fetchPage: (instrumentId, _interval, { before, limit }, signal) => {
      events.push(`fetch ${instrumentId}`);
      return new Promise((resolve) => {
        fetches.push({ instrumentId, before, limit, signal, resolve });
      });
    },
  };
  /** Delivers to every listener ever registered for the instrument, as a message already in flight would. */
  const push = (value: Bar, revised = false) => {
    for (const entry of listeners)
      if (entry.instrumentId === value.instrumentId) entry.listener({ bar: value, revised });
  };
  const resync = () => {
    for (const listener of resyncs) listener();
  };
  return { source, fetches, push, resync, events };
}

function recordingSink() {
  const calls: { kind: 'setData' | 'update'; bars: Bar[]; historical?: boolean }[] = [];
  const sink: BarSink = {
    setData: (bars) => calls.push({ kind: 'setData', bars: [...bars] }),
    update: (value, historical) => calls.push({ kind: 'update', bars: [value], historical }),
  };
  return { sink, calls };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('BarFeed merge', () => {
  it('subscribes before it requests the snapshot', async () => {
    const { source, events } = fakeSource();
    new BarFeed(source, recordingSink().sink).show(A, '5m');
    await settle();
    expect(events).toEqual([`subscribe ${A}`, `fetch ${A}`]);
  });

  it('drops buffered pushes with seq <= asOfSeq and applies the newer ones in order', async () => {
    const { source, fetches, push } = fakeSource();
    const { sink, calls } = recordingSink();
    const feed = new BarFeed(source, sink);
    feed.show(A, '5m');
    await settle();

    push(bar(A, 300, 5, '10'));
    push(bar(A, 300, 10, '11'));
    push(bar(A, 600, 12, '12'));
    push(bar(A, 600, 13, '13'));
    fetches[0]?.resolve(page([bar(A, 0, 3), bar(A, 300, 10, '11')], 10));
    await settle();

    const afterSnapshot = calls.slice(calls.findIndex((call) => call.bars.length === 2));
    expect(afterSnapshot.map((call) => call.kind)).toEqual(['setData', 'update', 'update']);
    expect(afterSnapshot.slice(1).map((call) => call.bars[0]?.seq)).toEqual([12, 13]);
    expect(feed.data.map((value) => value.seq)).toEqual([3, 10, 13]);
  });

  it('ignores the late REST answer and pushes for B after a quick A → B → A', async () => {
    const { source, fetches, push } = fakeSource();
    const { sink, calls } = recordingSink();
    const feed = new BarFeed(source, sink);
    feed.show(A, '5m');
    await settle();
    feed.show(B, '5m');
    await settle();
    feed.show(A, '5m');
    await settle();

    const [firstA, onlyB, secondA] = fetches;
    expect(firstA?.signal.aborted).toBe(true);
    expect(onlyB?.signal.aborted).toBe(true);
    onlyB?.resolve(page([bar(B, 0, 50, '99')], 50));
    firstA?.resolve(page([bar(A, 0, 1, '1')], 1));
    await settle();
    push(bar(B, 300, 51, '98'));
    secondA?.resolve(page([bar(A, 0, 2, '10')], 2));
    await settle();
    push(bar(B, 600, 52, '97'));

    const drawn = calls.flatMap((call) => call.bars);
    expect(drawn.every((value) => value.instrumentId === A)).toBe(true);
    expect(feed.data).toEqual([bar(A, 0, 2, '10')]);
  });

  it('refetches the snapshot when the buffer overflows', async () => {
    const { source, fetches, push } = fakeSource();
    const feed = new BarFeed(source, recordingSink().sink);
    feed.show(A, '5m');
    await settle();
    for (let seq = 1; seq <= MAX_BUFFERED + 1; seq++) push(bar(A, 300, seq));

    expect(fetches).toHaveLength(2);
    expect(fetches[0]?.signal.aborted).toBe(true);
    fetches[1]?.resolve(page([bar(A, 300, MAX_BUFFERED + 1)], MAX_BUFFERED + 1));
    await settle();
    expect(feed.data.map((value) => value.seq)).toEqual([MAX_BUFFERED + 1]);
  });

  it('patches a revised older bar in place from a fresh range request', async () => {
    const { source, fetches, push } = fakeSource();
    const { sink, calls } = recordingSink();
    const feed = new BarFeed(source, sink);
    feed.show(A, '5m');
    await settle();
    fetches[0]?.resolve(page([bar(A, 0, 1), bar(A, 300, 2), bar(A, 600, 3)], 3));
    await settle();

    push(bar(A, 300, 9, '12'), true);
    await settle();
    expect(fetches[1]).toMatchObject({ before: '301', limit: 1 });
    expect(calls.at(-1)?.kind).toBe('setData');

    fetches[1]?.resolve(page([bar(A, 300, 9, '12')], 9));
    await settle();
    expect(calls.at(-1)).toMatchObject({ kind: 'update', historical: true });
    expect(feed.data[1]?.close).toBe('12');
  });

  it('prepends one older page at a time', async () => {
    const { source, fetches } = fakeSource();
    const { sink, calls } = recordingSink();
    const feed = new BarFeed(source, sink);
    feed.show(A, '5m');
    await settle();
    fetches[0]?.resolve(page([bar(A, 600, 3)], 3, '600'));
    await settle();

    void feed.loadOlder();
    void feed.loadOlder();
    expect(fetches).toHaveLength(2);
    fetches[1]?.resolve(page([bar(A, 0, 1), bar(A, 300, 2)], 2, null));
    await settle();
    expect(calls.at(-1)?.bars.map((value) => value.time)).toEqual([0, 300, 600]);
    void feed.loadOlder();
    expect(fetches).toHaveLength(2);
  });

  it('stops drawing while hidden and draws the latest state once shown again', async () => {
    const { source, fetches, push } = fakeSource();
    const { sink, calls } = recordingSink();
    const feed = new BarFeed(source, sink);
    feed.show(A, '5m');
    await settle();
    fetches[0]?.resolve(page([bar(A, 0, 1)], 1));
    await settle();
    const drawnBefore = calls.length;

    feed.setVisible(false);
    push(bar(A, 0, 2, '11'));
    push(bar(A, 300, 3, '12'));
    expect(calls).toHaveLength(drawnBefore);

    feed.setVisible(true);
    expect(calls).toHaveLength(drawnBefore + 1);
    expect(calls.at(-1)).toMatchObject({ kind: 'setData' });
    expect(calls.at(-1)?.bars.map((value) => value.seq)).toEqual([2, 3]);
  });

  it('runs the merge again on resync without losing older pages', async () => {
    const { source, fetches, push, resync } = fakeSource();
    const feed = new BarFeed(source, recordingSink().sink);
    feed.show(A, '5m');
    await settle();
    fetches[0]?.resolve(page([bar(A, 300, 2), bar(A, 600, 3)], 3, '300'));
    await settle();
    void feed.loadOlder();
    fetches[1]?.resolve(page([bar(A, 0, 1)], 1, null));
    await settle();

    resync();
    push(bar(A, 900, 7));
    fetches[2]?.resolve(page([bar(A, 600, 4), bar(A, 900, 6)], 6, '600'));
    await settle();
    expect(feed.data.map((value) => [value.time, value.seq])).toEqual([
      [0, 1],
      [300, 2],
      [600, 4],
      [900, 7],
    ]);
  });

  it('marks only the hole a resync snapshot cannot fill (plan-06 §4)', async () => {
    const { source, fetches, resync } = fakeSource();
    const gaps: BarGap[][] = [];
    const feed = new BarFeed(source, {
      ...recordingSink().sink,
      setGaps: (value) => gaps.push([...value]),
    });
    feed.show(A, '5m');
    await settle();
    fetches[0]?.resolve(page([bar(A, 300, 1), bar(A, 600, 2)], 2, null));
    await settle();
    expect(gaps.at(-1)).toEqual([]);

    resync();
    fetches[1]?.resolve(page([bar(A, 600, 3), bar(A, 900, 4)], 4, null));
    await settle();
    expect(gaps.at(-1)).toEqual([]);

    resync();
    fetches[2]?.resolve(page([bar(A, 900, 5), bar(A, 1800, 6)], 6, null));
    await settle();
    expect(gaps.at(-1)).toEqual([{ from: 900, to: 1800 }]);
  });
});
