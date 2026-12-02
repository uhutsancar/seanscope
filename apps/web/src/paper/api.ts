import { useQuery } from '@tanstack/react-query';
import { z } from 'zod';
import { apiRequest } from '../api/client';

// Amounts arrive as invariant decimal strings; they are parsed for display only, never summed back to the server.
const decimal = z.string().regex(/^-?\d+(\.\d+)?$/);

export const ORDER_SIDES = ['buy', 'sell'] as const;
export const ORDER_TYPES = ['limit', 'market'] as const;
export const TIMES_IN_FORCE = ['day', 'gtc'] as const;
export type OrderSide = (typeof ORDER_SIDES)[number];
export type OrderType = (typeof ORDER_TYPES)[number];
export type TimeInForce = (typeof TIMES_IN_FORCE)[number];

export const orderSchema = z.object({
  id: z.string(),
  instrumentId: z.string(),
  side: z.enum(ORDER_SIDES),
  type: z.enum(ORDER_TYPES),
  tif: z.enum(TIMES_IN_FORCE),
  quantity: decimal,
  limitPrice: decimal.nullable(),
  filledQuantity: decimal,
  avgFillPrice: decimal.nullable(),
  reservedAmount: decimal,
  currency: z.string(),
  status: z.enum(['open', 'partially_filled', 'filled', 'canceled', 'expired', 'rejected']),
  rejectCode: z.string().nullable(),
  createdAt: z.string(),
  updatedAt: z.string(),
  expiresAt: z.string().nullable(),
});
export type Order = z.infer<typeof orderSchema>;

const fillSchema = z.object({
  id: z.string(),
  orderId: z.string(),
  instrumentId: z.string(),
  side: z.enum(ORDER_SIDES),
  quantity: decimal,
  price: decimal,
  commission: decimal,
  occurredAt: z.string(),
});
export type Fill = z.infer<typeof fillSchema>;

const positionSchema = z.object({
  instrumentId: z.string(),
  quantity: decimal,
  reservedQuantity: decimal,
  availableQuantity: decimal,
  avgCost: decimal,
  currency: z.string(),
});
export type Position = z.infer<typeof positionSchema>;

const balanceSchema = z.object({
  currency: z.string(),
  balance: decimal,
  reserved: decimal,
  available: decimal,
});
export type Balance = z.infer<typeof balanceSchema>;

const accountSchema = z.object({ id: z.string(), commissionRates: z.record(z.string(), decimal) });

const tickRuleSchema = z.object({ market: z.string(), from: decimal, to: decimal.nullable(), tick: decimal });
export type TickRule = z.infer<typeof tickRuleSchema>;

export type OrderView = 'open' | 'closed';
const ORDER_PAGE = 50;

/** Every account query shares this prefix, so one "account changed" signal refreshes them all. */
export const paperKeys = {
  all: ['paper'] as const,
  orders: (view: OrderView) => ['paper', 'orders', view] as const,
  fills: ['paper', 'fills'] as const,
  positions: ['paper', 'positions'] as const,
  balances: ['paper', 'balances'] as const,
  account: ['paper', 'account'] as const,
};

export const useOrders = (view: OrderView) =>
  useQuery({
    queryKey: paperKeys.orders(view),
    queryFn: ({ signal }) =>
      apiRequest(`/api/paper/orders?status=${view}&limit=${String(ORDER_PAGE)}`, z.array(orderSchema), {
        signal,
      }),
  });

export const useFills = () =>
  useQuery({
    queryKey: paperKeys.fills,
    queryFn: ({ signal }) =>
      apiRequest(`/api/paper/fills?limit=${String(ORDER_PAGE)}`, z.array(fillSchema), { signal }),
  });

export const usePositions = () =>
  useQuery({
    queryKey: paperKeys.positions,
    queryFn: ({ signal }) => apiRequest('/api/paper/positions', z.array(positionSchema), { signal }),
  });

export const useBalances = () =>
  useQuery({
    queryKey: paperKeys.balances,
    queryFn: ({ signal }) => apiRequest('/api/paper/balances', z.array(balanceSchema), { signal }),
  });

export const useAccount = () =>
  useQuery({
    queryKey: paperKeys.account,
    queryFn: ({ signal }) => apiRequest('/api/paper/account', accountSchema, { signal }),
    staleTime: Infinity,
  });

/** The same table the server checks limit prices against; it does not change while the app runs. */
export const useTickRules = () =>
  useQuery({
    queryKey: ['tick-sizes'],
    queryFn: ({ signal }) => apiRequest('/api/tick-sizes', z.array(tickRuleSchema), { signal }),
    staleTime: Infinity,
  });

export function cancelOrder(orderId: string): Promise<Order> {
  return apiRequest(`/api/paper/orders/${encodeURIComponent(orderId)}/cancel`, orderSchema, {
    method: 'POST',
  });
}
