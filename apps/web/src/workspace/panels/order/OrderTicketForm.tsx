import type { Instrument } from '../../../catalog/instruments';
import { ORDER_SIDES, ORDER_TYPES } from '../../../paper/api';
import button from '../../../ui/button.module.css';
import styles from '../OrderEntryPanel.module.css';
import { Segmented } from '../PanelParts';
import { PriceField } from './PriceField';
import type { Draft, TicketCheck } from './ticket';
import { TicketSummary } from './TicketSummary';

const SIDE_LABELS = { buy: 'Al', sell: 'Sat' } as const;
const TYPE_LABELS = { limit: 'Limit', market: 'Piyasa' } as const;

interface OrderTicketFormProps {
  draft: Draft;
  check: TicketCheck;
  instrument: Instrument | undefined;
  tickLabel: string | null;
  notice: string | null;
  status: string | null;
  edit: (patch: Partial<Omit<Draft, 'idempotencyKey'>>) => void;
  stepPrice: (direction: 1 | -1) => void;
  onReview: () => void;
  fieldId: (name: string) => string;
}

export function OrderTicketForm(props: OrderTicketFormProps) {
  const { draft, check, instrument, tickLabel, notice, status, edit, stepPrice, onReview, fieldId } = props;
  return (
    <form
      className={styles.form}
      data-side={draft.side}
      onSubmit={(event) => {
        event.preventDefault();
        if (check.request) onReview();
      }}
    >
      {notice && (
        <p className={styles.notice} role="status">
          {notice}
        </p>
      )}
      <Segmented
        legend="Yön"
        name={fieldId('side')}
        options={ORDER_SIDES}
        labels={SIDE_LABELS}
        value={draft.side}
        onChange={(side) => {
          edit({ side });
        }}
      />
      <Segmented
        legend="Emir tipi"
        name={fieldId('type')}
        options={ORDER_TYPES}
        labels={TYPE_LABELS}
        value={draft.type}
        onChange={(type) => {
          edit({ type });
        }}
      />
      <label className={styles.field} htmlFor={fieldId('quantity')}>
        <span>Adet</span>
        <input
          id={fieldId('quantity')}
          className={styles.input}
          inputMode="numeric"
          autoComplete="off"
          value={draft.quantity}
          onChange={(event) => {
            edit({ quantity: event.target.value });
          }}
        />
      </label>
      {draft.type === 'limit' && (
        <PriceField
          id={fieldId('price')}
          value={draft.price}
          tickLabel={tickLabel}
          offTick={check.offTick}
          onChange={(price) => {
            edit({ price });
          }}
          onStep={stepPrice}
        />
      )}
      <label className={styles.field} htmlFor={fieldId('validity')}>
        <span>Geçerlilik</span>
        <select
          id={fieldId('validity')}
          className={styles.input}
          value={draft.validity}
          onChange={(event) => {
            edit({ validity: event.target.value === 'gtc' ? 'gtc' : 'day' });
          }}
        >
          <option value="day">Gün sonuna kadar</option>
          <option value="gtc">İptal edilene kadar (en çok 30 gün)</option>
        </select>
      </label>
      {instrument && (
        <TicketSummary
          instrument={instrument}
          side={draft.side}
          market={draft.type === 'market'}
          quantity={check.quantity}
          limitPrice={check.price}
        />
      )}
      <button
        type="submit"
        className={[button.primary, button.compact, styles.submit].join(' ')}
        disabled={check.request === null}
      >
        {draft.side === 'buy' ? 'Alış emrini incele' : 'Satış emrini incele'}
      </button>
      {status && (
        <p className={styles.status} role="status">
          {status}
        </p>
      )}
    </form>
  );
}
