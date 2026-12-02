import { useQuery, type QueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { apiRequest } from '../api/client';

export const instrumentSchema = z.object({
  id: z.string(),
  code: z.string(),
  symbol: z.string(),
  market: z.enum(['BIST', 'US']),
  name: z.string(),
  currency: z.string(),
});

export type Instrument = z.infer<typeof instrumentSchema>;

const SEARCH_LIMIT = 12;
const SEARCH_STALE_MS = 5 * 60_000;
const instrumentListSchema = z.array(instrumentSchema);

const instrumentKey = (id: string) => ['instrument', id] as const;

export function useInstrumentSearch(query: string) {
  const q = query.trim();
  return useQuery({
    queryKey: ['instruments', 'search', q],
    queryFn: ({ signal }) =>
      apiRequest(
        `/api/instruments?${new URLSearchParams({ q, limit: String(SEARCH_LIMIT) }).toString()}`,
        instrumentListSchema,
        { signal },
      ),
    enabled: q.length > 0,
    staleTime: SEARCH_STALE_MS,
    placeholderData: (previous) => previous,
  });
}

/** The catalogue never changes while the app runs, so one fetch per instrument is enough. */
export function useInstrument(id: string | null) {
  return useQuery({
    queryKey: instrumentKey(id ?? ''),
    queryFn: () => apiRequest(`/api/instruments/${encodeURIComponent(id ?? '')}`, instrumentSchema),
    enabled: id !== null,
    staleTime: Infinity,
  });
}

export function primeInstruments(queryClient: QueryClient, instruments: readonly Instrument[]): void {
  for (const instrument of instruments) queryClient.setQueryData(instrumentKey(instrument.id), instrument);
}
