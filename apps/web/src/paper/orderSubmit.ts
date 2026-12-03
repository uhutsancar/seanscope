import { ApiError, apiRequest } from '../api/client';
import { orderSchema, type Order, type OrderSide, type OrderType, type TimeInForce } from './api';

export interface OrderRequest {
  instrumentId: string;
  side: OrderSide;
  type: OrderType;
  tif: TimeInForce;
  quantity: number;
  limitPrice?: number;
}

export type SubmitOutcome =
  | { kind: 'accepted'; order: Order }
  | { kind: 'refused'; message: string; code: string | undefined }
  | { kind: 'unknown' };

export interface SubmitDeps {
  post: (request: OrderRequest, key: string) => Promise<Order>;
  wait: (ms: number) => Promise<void>;
  /** Called each time an attempt ends without an answer: the order may or may not exist yet. */
  onUncertain: () => void;
}

const REQUEST_TIMEOUT_MS = 10_000;
const RETRY_DELAYS_MS = [1_000, 2_000, 4_000, 8_000, 8_000, 8_000, 8_000, 8_000];

export const postOrder = (request: OrderRequest, key: string): Promise<Order> =>
  apiRequest('/api/paper/orders', orderSchema, {
    method: 'POST',
    body: request,
    headers: { 'Idempotency-Key': key },
    signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
  });

export const defaultSubmitDeps = (onUncertain: () => void): SubmitDeps => ({
  post: postOrder,
  wait: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
  onUncertain,
});

/** The server's code when a write lost a race with a concurrent request; nothing of it was committed. */
const CONFLICT_CODE = 'conflict';

/**
 * A refusal is final; a lost answer, a timeout, a 5xx or a 429 may hide a committed order, so retry the same key.
 * So is a conflict: it rolled the attempt back, and the next one either places the order or replays the one the
 * concurrent request placed.
 */
const isDefinitive = (error: unknown): error is ApiError =>
  error instanceof ApiError && error.status < 500 && error.status !== 429 && error.code !== CONFLICT_CODE;

/**
 * Sends one ticket. Every attempt carries the same Idempotency-Key, so however many times the network fails the
 * server creates at most one order and answers each retry with that same order.
 */
export async function submitOrder(
  request: OrderRequest,
  key: string,
  deps: SubmitDeps,
): Promise<SubmitOutcome> {
  for (let attempt = 0; attempt <= RETRY_DELAYS_MS.length; attempt++) {
    try {
      return { kind: 'accepted', order: await deps.post(request, key) };
    } catch (error) {
      if (isDefinitive(error)) {
        return { kind: 'refused', message: error.problem.title ?? 'Emir reddedildi.', code: error.code };
      }
      const delay = RETRY_DELAYS_MS[attempt];
      if (delay === undefined) break;
      deps.onUncertain();
      await deps.wait(delay);
    }
  }
  return { kind: 'unknown' };
}
