import { z } from 'zod';

/** Prices travel as decimal strings; they become numbers only when handed to a chart or formatted for display. */
const decimal = z.string().regex(/^-?\d+(\.\d+)?$/);

export const DATA_STATUSES = [
  'live',
  'stale',
  'closed',
  'disconnected',
  'none',
  'budget_exhausted',
  'failed',
  'live_limit',
] as const;
export type DataStatus = (typeof DATA_STATUSES)[number];

export const quoteSchema = z.object({
  instrumentId: z.string(),
  feed: z.string(),
  bid: decimal.nullable(),
  ask: decimal.nullable(),
  last: decimal.nullable(),
  changePct: decimal.nullable(),
  asOf: z.number().nullable(),
  status: z.enum(DATA_STATUSES),
  seq: z.number(),
});
export type Quote = z.infer<typeof quoteSchema>;
export const quoteListSchema = z.array(quoteSchema);

export const barSchema = z.object({
  instrumentId: z.string(),
  feed: z.string(),
  interval: z.string(),
  /** Bucket start, Unix seconds UTC. */
  time: z.number(),
  open: decimal,
  high: decimal,
  low: decimal,
  close: decimal,
  volume: decimal,
  isFinal: z.boolean(),
  revision: z.number(),
  seq: z.number(),
});
export type Bar = z.infer<typeof barSchema>;

export const barPageSchema = z.object({
  bars: z.array(barSchema),
  nextBefore: z.string().nullable(),
  feed: z.string(),
  asOfSeq: z.number(),
});
export type BarPage = z.infer<typeof barPageSchema>;

/** One feed's state; the provider fields are null for the synthetic feed. */
export const feedStatusSchema = z.object({
  feed: z.string(),
  status: z.enum(DATA_STATUSES),
  openMarkets: z.array(z.string()),
  asOf: z.number(),
  markets: z.array(z.string()).default([]),
  reason: z.string().nullish(),
  lastSuccessAt: z.number().nullish(),
  lastDataAt: z.number().nullish(),
  liveSymbols: z.number().nullish(),
  liveLimit: z.number().nullish(),
});
export type FeedStatus = z.infer<typeof feedStatusSchema>;

export type FeedStatuses = ReadonlyMap<string, FeedStatus>;

/** The feed that serves a market (each status names its markets); without a market, the first one. */
export const feedFor = (feeds: FeedStatuses, market: string | undefined): FeedStatus | null => {
  for (const feed of feeds.values()) if (market === undefined || feed.markets.includes(market)) return feed;
  return null;
};

/** plan-05 §3, §5: a periodic feed whose last refresh failed or whose budget is gone says so over its data. */
export const providerStatusOf = (feed: FeedStatus | null): DataStatus | null => {
  if (feed?.feed !== 'apinoktam-snapshot' || !feed.reason) return null;
  return feed.reason === 'budget_exhausted' ? 'budget_exhausted' : 'failed';
};

export const subscribeResultSchema = z.object({ feed: z.string(), status: z.enum(DATA_STATUSES) });

/** plan-00 §11: every price surface names its source and state in words. */
const FEED_LABELS: Record<string, string> = {
  synthetic: 'Sentetik',
  'alpaca-iex': 'Canlı IEX',
  'apinoktam-snapshot': 'Periyodik BIST verisi',
};

export const feedLabel = (feed: string | undefined): string =>
  (feed === undefined ? undefined : FEED_LABELS[feed]) ?? 'Veri yok / kullanılamıyor';

const STATUS_LABELS: Record<Exclude<DataStatus, 'live'>, string> = {
  stale: 'Gecikmiş',
  closed: 'Seans kapalı',
  disconnected: 'Bağlantı koptu',
  none: 'Veri yok / kullanılamıyor',
  budget_exhausted: 'Bütçe tükendi',
  failed: 'Taze veri alınamadı',
  live_limit: 'Canlı limit dolu (30)',
};

const REASON_LABELS: Record<string, string> = {
  timeout: 'zaman aşımı',
  rate_limited: 'sağlayıcı istek sınırı (429)',
  credits_exhausted: 'sağlayıcı kredisi bitti',
  invalid_key: 'geçersiz anahtar',
  invalid_payload: 'beklenmeyen yanıt',
  network_error: 'ağ hatası',
  budget_unavailable: 'bütçe okunamadı',
  budget_exhausted: 'bütçe tükendi',
};

/** The worker's reason code in words; HTTP codes are shown as they are. */
export const reasonLabel = (reason: string | null | undefined): string => {
  if (!reason) return 'bilinmeyen sebep';
  const code = /^http_(\d{3})$/.exec(reason)?.[1];
  return code ? `HTTP ${code}` : (REASON_LABELS[reason] ?? reason);
};

/** A live surface shows its feed's name; any other state replaces it, so the word on screen is never stale. */
export const surfaceLabel = (
  feed: string | undefined,
  status: DataStatus,
  reason?: string | null,
): string => {
  if (status === 'live') return feedLabel(feed);
  if (status === 'failed' && reason) return `${STATUS_LABELS.failed}: ${reasonLabel(reason)}`;
  return STATUS_LABELS[status];
};
