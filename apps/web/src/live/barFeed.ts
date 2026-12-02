import type { BarUpdate, Retained } from './connection';
import type { Bar, BarPage } from './messages';

export const MAX_BUFFERED = 2_000;
const MAX_PAGE = 1_000;
const RETRY_MS = 5_000;

export interface BarSource {
  retain: (instrumentId: string, interval: string) => Retained;
  listen: (instrumentId: string, interval: string, listener: (update: BarUpdate) => void) => () => void;
  onResync: (listener: () => void) => () => void;
  fetchPage: (
    instrumentId: string,
    interval: string,
    page: { before: string | null; limit: number | null },
    signal: AbortSignal,
  ) => Promise<BarPage>;
}

/** Where bars are drawn. update() is only ever called for the last bar or a newer one, unless historical. */
export interface BarSink {
  setData: (bars: readonly Bar[]) => void;
  update: (bar: Bar, historical: boolean) => void;
  /** Called before setData with the holes found so far (plan-06 §4). */
  setGaps?: (gaps: readonly BarGap[]) => void;
}

/** A hole between two drawn bars (bar times, seconds) that the snapshot after a resync could not fill. */
export interface BarGap {
  from: number;
  to: number;
}

export const INTERVAL_SECONDS: Readonly<Record<string, number>> = {
  '1m': 60,
  '5m': 300,
  '15m': 900,
  '1h': 3_600,
};

// Longer holes are almost always a closed market (night, weekend), which is not missing data.
const MAX_MARKED_GAP_SECONDS = 4 * 3_600;

export type FeedPhase = 'idle' | 'loading' | 'ready' | 'error';

interface Generation {
  instrumentId: string;
  interval: string;
  abort: AbortController;
  /** Live messages held until the snapshot lands; null once it has. */
  buffer: BarUpdate[] | null;
  release: () => void;
}

/**
 * plan-03 §6 history + live merge for one chart. Each symbol/interval change starts a new generation: the old
 * one's requests are aborted and its late responses and pushes no longer match, so they are dropped. Subscribe goes
 * out before the snapshot request; pushes wait in a bounded buffer and only those newer than asOfSeq are applied.
 */
export class BarFeed {
  private current: Generation | null = null;
  private bars: Bar[] = [];
  private gaps: readonly BarGap[] = [];
  private nextBefore: string | null = null;
  private loadingOlder = false;
  private revising = false;
  private readonly revisions = new Set<number>();
  private visible = true;
  private dirty = false;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly stopResync: () => void;

  constructor(
    private readonly source: BarSource,
    private readonly sink: BarSink,
    private readonly onPhase: (phase: FeedPhase) => void = () => undefined,
    /** Null takes the server's default page; a panel that needs only the latest bar asks for one. */
    private readonly snapshotLimit: number | null = null,
  ) {
    this.stopResync = source.onResync(() => {
      if (this.current) this.reload(this.current);
    });
  }

  get data(): readonly Bar[] {
    return this.bars;
  }

  show(instrumentId: string | null, interval: string): void {
    const current = this.current;
    if (current?.instrumentId === instrumentId && current.interval === interval) return;
    this.end();
    this.bars = [];
    this.gaps = [];
    this.nextBefore = null;
    this.draw();
    if (instrumentId === null) {
      this.onPhase('idle');
      return;
    }
    const generation: Generation = {
      instrumentId,
      interval,
      abort: new AbortController(),
      buffer: [],
      release: () => undefined,
    };
    this.current = generation;
    this.onPhase('loading');
    const stopListening = this.source.listen(instrumentId, interval, (update) => {
      this.receive(generation, update);
    });
    const retained = this.source.retain(instrumentId, interval);
    generation.release = () => {
      stopListening();
      retained.release();
    };
    void retained.ready.then(() => this.loadSnapshot(generation));
  }

  /** A hidden chart keeps merging but stops drawing; the latest state is drawn once when it shows again. */
  setVisible(visible: boolean): void {
    this.visible = visible;
    if (visible && this.dirty) this.draw();
  }

  /** Called when the chart is scrolled near its left edge; one page request at a time. */
  async loadOlder(): Promise<void> {
    const generation = this.current;
    const cursor = this.nextBefore;
    if (!generation || generation.buffer || this.loadingOlder || cursor === null) return;
    this.loadingOlder = true;
    const signal = generation.abort.signal;
    try {
      const page = await this.source.fetchPage(
        generation.instrumentId,
        generation.interval,
        { before: cursor, limit: null },
        signal,
      );
      if (!this.isCurrent(generation, signal) || this.nextBefore !== cursor) return;
      const first = this.bars[0];
      const older = first ? page.bars.filter((bar) => bar.time < first.time) : page.bars;
      this.bars = older.concat(this.bars);
      this.nextBefore = page.nextBefore;
      this.draw();
    } catch {
      // The cursor is kept, so the next scroll to the edge asks again; an aborted page's generation is gone.
      return;
    } finally {
      if (generation === this.current) this.loadingOlder = false;
    }
  }

  dispose(): void {
    this.end();
    this.stopResync();
  }

  private end(): void {
    const previous = this.current;
    this.current = null;
    this.loadingOlder = false;
    this.revising = false;
    this.revisions.clear();
    this.clearRetry();
    if (!previous) return;
    previous.abort.abort();
    previous.release();
  }

  private isCurrent(generation: Generation, signal: AbortSignal): boolean {
    return generation === this.current && !signal.aborted;
  }

  private receive(generation: Generation, update: BarUpdate): void {
    const { bar } = update;
    if (generation !== this.current) return;
    if (bar.instrumentId !== generation.instrumentId || bar.interval !== generation.interval) return;
    if (generation.buffer) {
      generation.buffer.push(update);
      if (generation.buffer.length > MAX_BUFFERED) this.reload(generation);
      return;
    }
    this.apply(generation, bar);
  }

  /** Reconnect, resync or buffer overflow: run the merge again on a fresh snapshot, keeping older pages. */
  private reload(generation: Generation): void {
    generation.abort.abort();
    generation.abort = new AbortController();
    generation.buffer = [];
    this.loadingOlder = false;
    this.revising = false;
    this.revisions.clear();
    this.clearRetry();
    void this.loadSnapshot(generation);
  }

  private async loadSnapshot(generation: Generation): Promise<void> {
    const signal = generation.abort.signal;
    if (!this.isCurrent(generation, signal)) return;
    let page: BarPage;
    try {
      page = await this.source.fetchPage(
        generation.instrumentId,
        generation.interval,
        { before: null, limit: this.snapshotLimit },
        signal,
      );
    } catch {
      if (!this.isCurrent(generation, signal)) return;
      this.onPhase('error');
      this.retryTimer = setTimeout(() => {
        this.reload(generation);
      }, RETRY_MS);
      return;
    }
    if (!this.isCurrent(generation, signal)) return;
    const buffered = generation.buffer ?? [];
    generation.buffer = null;
    this.merge(page, generation.interval);
    this.draw();
    for (const update of buffered) {
      if (update.bar.seq > page.asOfSeq) this.apply(generation, update.bar);
    }
    this.onPhase('ready');
  }

  private merge(page: BarPage, interval: string): void {
    this.markGap(page, interval);
    const first = page.bars[0];
    const older = first ? this.bars.filter((bar) => bar.time < first.time) : [];
    this.nextBefore = older.length > 0 ? this.nextBefore : page.nextBefore;
    this.bars = older.concat(page.bars);
  }

  /** After a reconnect or resync: the last bar we had and the next one the snapshot holds should be adjacent. */
  private markGap(page: BarPage, interval: string): void {
    const step = INTERVAL_SECONDS[interval];
    const before = this.bars.at(-1)?.time;
    if (step === undefined || before === undefined) return;
    const next = page.bars.find((bar) => bar.time > before);
    if (next && next.time - before > step && next.time - before <= MAX_MARKED_GAP_SECONDS) {
      this.gaps = [...this.gaps, { from: before, to: next.time }];
    }
  }

  private apply(generation: Generation, bar: Bar): void {
    const lastIndex = this.bars.length - 1;
    const last = this.bars[lastIndex];
    if (!last || bar.time > last.time) {
      this.bars.push(bar);
      this.drawOne(bar, false);
      return;
    }
    if (bar.time === last.time) {
      if (bar.seq <= last.seq) return;
      this.bars[lastIndex] = bar;
      this.drawOne(bar, false);
      return;
    }
    const index = this.indexOf(bar.time);
    const known = index < 0 ? undefined : this.bars[index];
    if (known && bar.seq > known.seq) this.revise(generation, bar.time);
  }

  /** A change to a bar before the last one: that range is read again over HTTP and patched in place. */
  private revise(generation: Generation, time: number): void {
    this.revisions.add(time);
    if (!this.revising) void this.fetchRevisions(generation);
  }

  private async fetchRevisions(generation: Generation): Promise<void> {
    const signal = generation.abort.signal;
    this.revising = true;
    while (this.revisions.size > 0 && this.isCurrent(generation, signal)) {
      const times = [...this.revisions];
      this.revisions.clear();
      const from = this.indexOf(Math.min(...times));
      const to = this.indexOf(Math.max(...times));
      const newest = this.bars[to];
      if (from < 0 || !newest) continue;
      try {
        const page = await this.source.fetchPage(
          generation.instrumentId,
          generation.interval,
          { before: String(newest.time + 1), limit: Math.min(to - from + 1, MAX_PAGE) },
          signal,
        );
        if (this.isCurrent(generation, signal)) this.patch(page.bars);
      } catch {
        if (!this.isCurrent(generation, signal)) return;
        for (const time of times) this.revisions.add(time);
        this.retryTimer = setTimeout(() => void this.fetchRevisions(generation), RETRY_MS);
        return;
      }
    }
    if (generation === this.current) this.revising = false;
  }

  private patch(fresh: readonly Bar[]): void {
    for (const bar of fresh) {
      const index = this.indexOf(bar.time);
      const known = index < 0 ? undefined : this.bars[index];
      if (!known || bar.seq <= known.seq) continue;
      this.bars[index] = bar;
      this.drawOne(bar, index < this.bars.length - 1);
    }
  }

  private indexOf(time: number): number {
    let low = 0;
    let high = this.bars.length - 1;
    while (low <= high) {
      const middle = (low + high) >> 1;
      const value = this.bars[middle]?.time ?? 0;
      if (value === time) return middle;
      if (value < time) low = middle + 1;
      else high = middle - 1;
    }
    return -1;
  }

  private draw(): void {
    if (!this.visible) {
      this.dirty = true;
      return;
    }
    this.dirty = false;
    this.sink.setGaps?.(this.gaps);
    this.sink.setData(this.bars);
  }

  private drawOne(bar: Bar, historical: boolean): void {
    if (!this.visible) {
      this.dirty = true;
      return;
    }
    this.sink.update(bar, historical);
  }

  private clearRetry(): void {
    if (this.retryTimer !== null) clearTimeout(this.retryTimer);
    this.retryTimer = null;
  }
}
