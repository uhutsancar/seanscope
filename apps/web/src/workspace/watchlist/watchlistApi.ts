import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { ApiError, apiRequest } from '../../api/client';
import { instrumentSchema, primeInstruments } from '../../catalog/instruments';
import { notify } from '../../notices/noticeStore';

const watchlistSchema = z.object({
  id: z.string(),
  name: z.string(),
  position: z.number(),
  version: z.number(),
  items: z.array(instrumentSchema),
});
export type Watchlist = z.infer<typeof watchlistSchema>;

const watchlistsKey = ['watchlists'] as const;
const itemsPath = (listId: string) => `/api/watchlists/${listId}/items`;

export function useWatchlists() {
  const queryClient = useQueryClient();
  return useQuery({
    queryKey: watchlistsKey,
    queryFn: async () => {
      const lists = await apiRequest('/api/watchlists', z.array(watchlistSchema));
      primeInstruments(
        queryClient,
        lists.flatMap((list) => list.items),
      );
      return lists;
    },
    staleTime: Infinity,
  });
}

const reportFailure = (error: unknown) => {
  notify(
    'warning',
    error instanceof ApiError && error.problem.title ? error.problem.title : 'Liste güncellenemedi.',
  );
};

function useListCache() {
  const queryClient = useQueryClient();
  const setLists = (update: (lists: Watchlist[]) => Watchlist[]) => {
    queryClient.setQueryData<Watchlist[]>(watchlistsKey, (lists) => (lists ? update(lists) : lists));
  };
  const replace = (list: Watchlist) => {
    setLists((lists) => lists.map((current) => (current.id === list.id ? list : current)));
  };
  const refetch = () => queryClient.invalidateQueries({ queryKey: watchlistsKey });
  return { setLists, replace, refetch };
}

interface ItemTarget {
  listId: string;
  instrumentId: string;
}

export function useWatchlistItemActions() {
  const { replace, refetch } = useListCache();
  return {
    add: useMutation({
      mutationFn: ({ listId, instrumentId }: ItemTarget) =>
        apiRequest(itemsPath(listId), watchlistSchema, { method: 'POST', body: { instrumentId } }),
      onSuccess: replace,
      onError: reportFailure,
    }),
    remove: useMutation({
      mutationFn: ({ listId, instrumentId }: ItemTarget) =>
        apiRequest(`${itemsPath(listId)}/${instrumentId}`, watchlistSchema, { method: 'DELETE' }),
      onSuccess: replace,
      onError: reportFailure,
    }),
    // Optimistic: the row moves at once; a refused order is rolled back by refetching the server's.
    reorder: useMutation({
      mutationFn: (list: Watchlist) =>
        apiRequest(itemsPath(list.id), watchlistSchema, {
          method: 'PUT',
          body: { instrumentIds: list.items.map((item) => item.id) },
        }),
      onMutate: replace,
      onSuccess: replace,
      onError: (error) => {
        reportFailure(error);
        void refetch();
      },
    }),
  };
}

export function useWatchlistListActions() {
  const { setLists, replace } = useListCache();
  return {
    create: useMutation({
      mutationFn: (name: string) =>
        apiRequest('/api/watchlists', watchlistSchema, { method: 'POST', body: { name } }),
      onSuccess: (list) => {
        setLists((lists) => [...lists, list]);
      },
      onError: reportFailure,
    }),
    rename: useMutation({
      mutationFn: ({ listId, name }: { listId: string; name: string }) =>
        apiRequest(`/api/watchlists/${listId}`, watchlistSchema, { method: 'PUT', body: { name } }),
      onSuccess: replace,
      onError: reportFailure,
    }),
    destroy: useMutation({
      mutationFn: (listId: string) =>
        apiRequest(`/api/watchlists/${listId}`, z.undefined(), { method: 'DELETE' }),
      onSuccess: (_, listId) => {
        setLists((lists) => lists.filter((list) => list.id !== listId));
      },
      onError: reportFailure,
    }),
  };
}
