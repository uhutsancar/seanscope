import { describe, expect, it } from 'vitest';
import { feedSurfaceStatus } from './feedStatus';
import { feedFor, reasonLabel, surfaceLabel, type FeedStatus } from './messages';

const feed = (overrides: Partial<FeedStatus>): FeedStatus => ({
  feed: 'synthetic',
  status: 'live',
  openMarkets: ['BIST', 'US'],
  asOf: 0,
  markets: ['BIST', 'US'],
  ...overrides,
});

describe('provider surface labels', () => {
  it('names the real feeds and the new states in words', () => {
    expect(surfaceLabel('apinoktam-snapshot', 'live')).toBe('Periyodik BIST verisi');
    expect(surfaceLabel('alpaca-iex', 'live')).toBe('Canlı IEX');
    expect(surfaceLabel('apinoktam-snapshot', 'failed', 'timeout')).toBe('Taze veri alınamadı: zaman aşımı');
    expect(surfaceLabel('apinoktam-snapshot', 'failed', 'http_503')).toBe('Taze veri alınamadı: HTTP 503');
    expect(surfaceLabel('apinoktam-snapshot', 'budget_exhausted')).toBe('Bütçe tükendi');
    expect(surfaceLabel('alpaca-iex', 'live_limit')).toBe('Canlı limit dolu (30)');
    expect(reasonLabel('rate_limited')).toBe('sağlayıcı istek sınırı (429)');
  });

  it('picks the feed that serves the market', () => {
    const bist = feed({ feed: 'apinoktam-snapshot', markets: ['BIST'] });
    const us = feed({ feed: 'alpaca-iex', markets: ['US'] });
    const feeds = new Map([
      [bist.feed, bist],
      [us.feed, us],
    ]);
    expect(feedFor(feeds, 'US')).toBe(us);
    expect(feedFor(feeds, 'BIST')).toBe(bist);
    expect(feedFor(new Map(), 'US')).toBeNull();
  });

  it('shows a failed refresh or a used-up budget over the periodic BIST data, even out of session', () => {
    const failed = feed({
      feed: 'apinoktam-snapshot',
      markets: ['BIST'],
      openMarkets: [],
      reason: 'timeout',
    });
    expect(feedSurfaceStatus('connected', failed, 'BIST')).toBe('failed');
    expect(feedSurfaceStatus('connected', { ...failed, reason: 'budget_exhausted' }, 'BIST')).toBe(
      'budget_exhausted',
    );
    expect(feedSurfaceStatus('connected', { ...failed, reason: null }, 'BIST')).toBe('closed');
    expect(feedSurfaceStatus('disconnected', failed, 'BIST')).toBe('disconnected');
  });
});
