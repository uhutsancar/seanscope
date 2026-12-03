import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/client';
import type { Order } from './api';
import { submitOrder, type OrderRequest, type SubmitDeps } from './orderSubmit';

const request: OrderRequest = {
  instrumentId: 'i',
  side: 'buy',
  type: 'limit',
  tif: 'day',
  quantity: 10,
  limitPrice: 250,
};
const order = { id: 'order-1' } as Order;

function deps(post: SubmitDeps['post']) {
  return { post: vi.fn(post), wait: vi.fn(() => Promise.resolve()), onUncertain: vi.fn() };
}

describe('submitOrder', () => {
  it('retries a lost answer with the same key until the order comes back', async () => {
    const replies = [new TypeError('Failed to fetch'), new DOMException('timeout', 'TimeoutError')];
    const d = deps(() => {
      const failure = replies.shift();
      return failure ? Promise.reject(failure) : Promise.resolve(order);
    });

    const outcome = await submitOrder(request, 'key-1', d);

    expect(outcome).toEqual({ kind: 'accepted', order });
    expect(d.post).toHaveBeenCalledTimes(3);
    expect(d.post.mock.calls.every(([, key]) => key === 'key-1')).toBe(true);
    expect(d.onUncertain).toHaveBeenCalledTimes(2);
  });

  it('treats 5xx, 429 and a lost race as uncertain but a business refusal as final', async () => {
    const replies = [new ApiError(503, {}), new ApiError(429, {}), new ApiError(409, { code: 'conflict' })];
    const flaky = deps(() => {
      const failure = replies.shift();
      return failure ? Promise.reject(failure) : Promise.resolve(order);
    });
    expect((await submitOrder(request, 'k', flaky)).kind).toBe('accepted');

    const refused = deps(() =>
      Promise.reject(
        new ApiError(422, { title: 'Kullanılabilir bakiye yetersiz.', code: 'insufficient_buying_power' }),
      ),
    );
    expect(await submitOrder(request, 'k', refused)).toEqual({
      kind: 'refused',
      message: 'Kullanılabilir bakiye yetersiz.',
      code: 'insufficient_buying_power',
    });
    expect(refused.post).toHaveBeenCalledTimes(1);

    const reused = deps(() =>
      Promise.reject(new ApiError(409, { title: 'Anahtar başka istekte.', code: 'idempotency_key_reused' })),
    );
    expect((await submitOrder(request, 'k', reused)).kind).toBe('refused');
    expect(reused.post).toHaveBeenCalledTimes(1);
  });

  it('gives up as unknown rather than guessing when the network never answers', async () => {
    const d = deps(() => Promise.reject(new TypeError('offline')));

    expect(await submitOrder(request, 'k', d)).toEqual({ kind: 'unknown' });
    expect(new Set(d.post.mock.calls.map(([, key]) => key))).toEqual(new Set(['k']));
  });
});
