import type { OrderSide, OrderType, TickRule, TimeInForce } from '../../../paper/api';
import { isOnTick, parseDecimal, parseQuantity } from '../../../paper/money';
import type { OrderRequest } from '../../../paper/orderSubmit';

export interface Draft {
  instrumentId: string | null;
  side: OrderSide;
  type: OrderType;
  quantity: string;
  price: string;
  validity: TimeInForce;
  /** One key per version of the ticket: every retry of this exact ticket reuses it, any edit replaces it. */
  idempotencyKey: string;
}

export const blankDraft = (instrumentId: string | null): Draft => ({
  instrumentId,
  side: 'buy',
  type: 'limit',
  quantity: '',
  price: '',
  validity: 'day',
  idempotencyKey: crypto.randomUUID(),
});

export const isDirty = (draft: Draft) => draft.quantity !== '' || draft.price !== '';

export const editDraft = (draft: Draft, patch: Partial<Omit<Draft, 'idempotencyKey'>>): Draft => ({
  ...draft,
  ...patch,
  idempotencyKey: crypto.randomUUID(),
});

export interface TicketCheck {
  request: OrderRequest | null;
  quantity: number | null;
  price: number | null;
  offTick: boolean;
}

/** What the form can send right now; null request while a field is missing or invalid. */
export function checkTicket(
  draft: Draft,
  market: string | undefined,
  rules: readonly TickRule[] | undefined,
): TicketCheck {
  const quantity = parseQuantity(draft.quantity);
  const price = draft.type === 'limit' ? parseDecimal(draft.price) : null;
  const offTick =
    price !== null && market !== undefined && rules !== undefined && !isOnTick(rules, market, price);
  const instrumentId = draft.instrumentId;
  const complete =
    instrumentId !== null && quantity !== null && (draft.type === 'market' || (price !== null && !offTick));
  return {
    quantity,
    price,
    offTick,
    request: complete
      ? {
          instrumentId,
          side: draft.side,
          type: draft.type,
          tif: draft.validity,
          quantity,
          ...(price !== null ? { limitPrice: price } : {}),
        }
      : null,
  };
}

const MARKET_BUY_BUFFER = 1.05;

export interface Estimate {
  amount: number;
  commission: number;
  /** What a buy would hold back: the limit amount, or the market buffer of plan-00 §8, plus commission. */
  reserve: number;
}

export function estimate(
  side: OrderSide,
  quantity: number,
  unitPrice: number,
  rate: number,
  market: boolean,
): Estimate {
  const amount = quantity * unitPrice;
  const commission = Math.floor(amount * rate * 100) / 100;
  const buffer = market && side === 'buy' ? MARKET_BUY_BUFFER : 1;
  return { amount, commission, reserve: side === 'buy' ? amount * buffer * (1 + rate) : 0 };
}
