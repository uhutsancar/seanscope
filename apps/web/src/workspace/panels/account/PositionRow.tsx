import { useInstrument } from '../../../catalog/instruments';
import { EMPTY_VALUE, formatPrice } from '../../../live/format';
import { useLiveQuote } from '../../../live/quoteStore';
import type { Position } from '../../../paper/api';
import { formatMoney, formatQuantity } from '../../../paper/money';
import styles from '../AccountPanels.module.css';
import { Cell, SymbolCell } from './AccountTable';

export function PositionRow({ position }: { position: Position }) {
  const market = useInstrument(position.instrumentId).data?.market;
  return (
    <tr>
      <SymbolCell instrumentId={position.instrumentId} />
      <Cell isNumeric>{formatQuantity(position.quantity)}</Cell>
      <Cell isNumeric>{formatQuantity(position.availableQuantity)}</Cell>
      <Cell isNumeric>{formatPrice(position.avgCost)}</Cell>
      {market ? <LiveValuation position={position} market={market} /> : <EmptyValuation />}
    </tr>
  );
}

/** Display only: the live price comes from the quote store, the position itself from the server (plan-04 §9). */
function LiveValuation({ position, market }: { position: Position; market: string }) {
  const { quote } = useLiveQuote(position.instrumentId, market);
  const last = quote?.last ?? null;
  const pnl = last === null ? null : (Number(last) - Number(position.avgCost)) * Number(position.quantity);
  const direction = pnl === null || pnl === 0 ? 'flat' : pnl > 0 ? 'rise' : 'fall';
  return (
    <>
      <Cell isNumeric>{formatPrice(last)}</Cell>
      <Cell isNumeric>
        <span className={styles.pnl} data-direction={direction}>
          {pnl === null ? EMPTY_VALUE : formatMoney(pnl, position.currency)}
        </span>
      </Cell>
    </>
  );
}

function EmptyValuation() {
  return (
    <>
      <Cell isNumeric>{EMPTY_VALUE}</Cell>
      <Cell isNumeric>{EMPTY_VALUE}</Cell>
    </>
  );
}
