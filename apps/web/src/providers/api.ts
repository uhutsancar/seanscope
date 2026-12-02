import { EMPTY_VALUE } from '../live/format';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { apiRequest } from '../api/client';

const instant = z.string().nullable();

const providerSchema = z.object({
  provider: z.string(),
  active: z.boolean(),
  markets: z.array(z.string()),
  requestLimit: z.number().nullable(),
  remaining: z.number().nullable(),
  status: z.string(),
  reason: z.string().nullable(),
  blockedUntil: instant,
  lastSuccessAt: instant,
  lastDataAt: instant,
  lastErrorAt: instant,
  liveSymbols: z.number().nullable(),
  liveLimit: z.number().nullable(),
});
export type ProviderStatus = z.infer<typeof providerSchema>;

const providersSchema = z.object({
  mode: z.string(),
  markets: z.array(z.object({ market: z.string(), provider: z.string(), feed: z.string() })),
  providers: z.array(providerSchema),
});
export type Providers = z.infer<typeof providersSchema>;

const estimateSchema = z.object({
  available: z.boolean(),
  reason: z.string().nullable(),
  interval: z.string(),
  remaining: z.number().nullable(),
  estimatedRequests: z.number(),
  maxRequests: z.number(),
  missingFrom: instant,
  missingTo: instant,
  lastRunStatus: z.string().nullable(),
  lastRunAt: instant,
});
export type BackfillEstimate = z.infer<typeof estimateSchema>;

const acceptedSchema = z.union([z.object({ commandId: z.string() }), estimateSchema]);

const samplesSchema = z.array(z.object({ time: z.number(), price: z.string() }));
export type PriceSample = z.infer<typeof samplesSchema>[number];

const PROVIDERS_KEY = ['providers'] as const;
const PROVIDERS_REFRESH_MS = 15_000;
const SAMPLES_REFRESH_MS = 60_000;

/** plan-05 §5: read from this installation's own records only; it never reaches a provider. */
export function useProviders() {
  return useQuery({
    queryKey: PROVIDERS_KEY,
    queryFn: ({ signal }) => apiRequest('/api/providers', providersSchema, { signal }),
    staleTime: PROVIDERS_REFRESH_MS,
    refetchInterval: PROVIDERS_REFRESH_MS,
  });
}

/** Which feed serves a market, once the settings are known. */
export function useMarketFeedName(market: string | undefined): string | undefined {
  const providers = useProviders();
  return providers.data?.markets.find((entry) => entry.market === market)?.feed;
}

export function useBackfillEstimate(instrumentId: string, interval: string, enabled: boolean) {
  return useQuery({
    queryKey: ['providers', 'backfill-estimate', instrumentId, interval],
    queryFn: ({ signal }) =>
      apiRequest(
        `/api/providers/alpaca/backfill-estimate?instrumentId=${instrumentId}&interval=${interval}`,
        estimateSchema,
        { signal },
      ),
    enabled,
  });
}

export function useRequestBackfill() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (request: { instrumentId: string; interval: string }) =>
      apiRequest('/api/providers/alpaca/backfill', acceptedSchema, { method: 'POST', body: request }),
    onSettled: () => client.invalidateQueries({ queryKey: PROVIDERS_KEY }),
  });
}

export function useRefreshBist() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: () =>
      apiRequest('/api/admin/providers/apinoktam/refresh', z.object({ commandId: z.string() }), {
        method: 'POST',
      }),
    onSettled: () => client.invalidateQueries({ queryKey: PROVIDERS_KEY }),
  });
}

export function usePriceSamples(instrumentId: string | null) {
  return useQuery({
    queryKey: ['price-samples', instrumentId],
    queryFn: ({ signal }) =>
      apiRequest(`/api/price-samples?instrumentId=${instrumentId ?? ''}`, samplesSchema, { signal }),
    enabled: instrumentId !== null,
    refetchInterval: SAMPLES_REFRESH_MS,
  });
}

const timeFormat = new Intl.DateTimeFormat('tr-TR', {
  dateStyle: 'short',
  timeStyle: 'medium',
  timeZone: 'Europe/Istanbul',
});

export const timeText = (value: string | number | null | undefined): string =>
  value === null || value === undefined ? EMPTY_VALUE : timeFormat.format(new Date(value));
