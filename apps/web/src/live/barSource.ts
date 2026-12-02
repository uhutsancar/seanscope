import { apiRequest } from '../api/client';
import type { BarSource } from './barFeed';
import { barKey, marketConnection } from './connection';
import { barPageSchema } from './messages';

/** The app's real bar source: the shared SignalR connection for pushes, GET /api/bars for history. */
export const liveBarSource: BarSource = {
  retain: (instrumentId, interval) => marketConnection.retain({ instrumentId, channel: 'bar', interval }),
  listen: (instrumentId, interval, listener) =>
    marketConnection.bars.add(barKey(instrumentId, interval), listener),
  onResync: (listener) => marketConnection.onResync(listener),
  fetchPage: (instrumentId, interval, { before, limit }, signal) => {
    const query = new URLSearchParams({ instrumentId, interval });
    if (before !== null) query.set('before', before);
    if (limit !== null) query.set('limit', String(limit));
    return apiRequest(`/api/bars?${query.toString()}`, barPageSchema, { signal });
  },
};
