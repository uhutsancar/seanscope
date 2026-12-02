export interface PreviewCandle {
  open: number;
  high: number;
  low: number;
  close: number;
  volume: number;
}

// mulberry32: a tiny deterministic generator, so the illustration is identical on every visit and in tests.
function random(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** A drifting random walk with a gentle trend, shaped to read as a believable session — never real data. */
export function previewSeries(count: number, seed: number, start = 100, trend = 0.0015): PreviewCandle[] {
  const next = random(seed);
  const candles: PreviewCandle[] = [];
  let close = start;
  for (let i = 0; i < count; i++) {
    const open = close;
    const move = (next() - 0.5 + trend * 20) * start * 0.018;
    close = Math.max(start * 0.4, open + move);
    const high = Math.max(open, close) + next() * start * 0.008;
    const low = Math.min(open, close) - next() * start * 0.008;
    candles.push({ open, high, low, close, volume: 0.3 + next() * 0.7 });
  }
  return candles;
}
