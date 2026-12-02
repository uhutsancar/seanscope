import { EMPTY_VALUE } from '../../../live/format';
import type { Instrument } from '../../../catalog/instruments';
import { useLiveQuote } from '../../../live/quoteStore';
import { useAccount, useBalances, usePositions, type OrderSide } from '../../../paper/api';
import { formatMoney, formatQuantity } from '../../../paper/money';
import styles from '../OrderEntryPanel.module.css';
import { estimate } from './ticket';

interface TicketSummaryProps {
  instrument: Instrument;
  side: OrderSide;
  market: boolean;
  quantity: number | null;
  limitPrice: number | null;
}

/** The live arithmetic under the form; the server recomputes everything and is the only authority. */
export function TicketSummary({ instrument, side, market, quantity, limitPrice }: TicketSummaryProps) {
  const { quote } = useLiveQuote(instrument.id, instrument.market);
  const balances = useBalances();
  const positions = usePositions();
  const account = useAccount();
  const quotePrice = side === 'buy' ? quote?.ask : quote?.bid;
  const unitPrice = market ? (quotePrice ? Number(quotePrice) : null) : limitPrice;
  const rate = Number(account.data?.commissionRates[instrument.market] ?? 0);
  const figures =
    quantity !== null && unitPrice !== null ? estimate(side, quantity, unitPrice, rate, market) : null;
  const available = balances.data?.find((b) => b.currency === instrument.currency)?.available;
  const sellable = positions.data?.find((p) => p.instrumentId === instrument.id)?.availableQuantity ?? '0';
  const money = (value: number | null | undefined) =>
    value === null || value === undefined ? EMPTY_VALUE : formatMoney(value, instrument.currency);

  return (
    <dl className={styles.summary} aria-live="polite">
      <div>
        <dt>Tahmini tutar</dt>
        <dd>{money(figures?.amount)}</dd>
      </div>
      <div>
        <dt>Tahmini komisyon</dt>
        <dd>{money(figures?.commission)}</dd>
      </div>
      {side === 'buy' && market && (
        <div>
          <dt>Ayrılacak (%5 tampon)</dt>
          <dd>{money(figures?.reserve)}</dd>
        </div>
      )}
      <div>
        <dt>Kullanılabilir bakiye</dt>
        <dd>{money(available === undefined ? undefined : Number(available))}</dd>
      </div>
      <div>
        <dt>Satılabilir adet</dt>
        <dd>{formatQuantity(sellable)}</dd>
      </div>
    </dl>
  );
}
