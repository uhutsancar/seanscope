import { EMPTY_VALUE } from '../../../live/format';
import type { Instrument } from '../../../catalog/instruments';
import { useLiveQuote } from '../../../live/quoteStore';
import type { OrderRequest } from '../../../paper/orderSubmit';
import { formatMoney, formatQuantity } from '../../../paper/money';
import button from '../../../ui/button.module.css';
import { DialogShell } from '../../../ui/Dialog';
import dialog from '../../../ui/Dialog.module.css';
import styles from '../OrderEntryPanel.module.css';
import { isBusy, type SubmitState } from './useOrderSubmission';

const SIDE_TEXT = { buy: 'Alış', sell: 'Satış' } as const;
const TIF_TEXT = { day: 'Gün sonuna kadar', gtc: 'İptal edilene kadar' } as const;

const STATUS_TEXT: Partial<Record<SubmitState['phase'], string>> = {
  sending: 'Gönderiliyor…',
  uncertain: 'Durum belirsiz, kontrol ediliyor. Aynı emir yeniden denenecek; ikinci bir emir oluşmaz.',
  unknown: 'Emrin durumu doğrulanamadı. Açık emirler panelinden kontrol et.',
};

interface OrderConfirmDialogProps {
  instrument: Instrument;
  request: OrderRequest;
  state: SubmitState;
  onConfirm: () => void;
  onClose: () => void;
}

/** Nothing is sent until this is confirmed; it spells out everything the order will do. */
export function OrderConfirmDialog({
  instrument,
  request,
  state,
  onConfirm,
  onClose,
}: OrderConfirmDialogProps) {
  const { quote } = useLiveQuote(instrument.id, instrument.market);
  const quoted = request.side === 'buy' ? quote?.ask : quote?.bid;
  const unitPrice = request.limitPrice ?? (quoted ? Number(quoted) : null);
  const busy = isBusy(state);
  const message = state.phase === 'refused' ? state.message : STATUS_TEXT[state.phase];
  const price =
    request.limitPrice === undefined ? 'Piyasa fiyatı' : formatMoney(request.limitPrice, instrument.currency);
  const rows: [string, string][] = [
    ['Sembol', `${instrument.symbol} (${instrument.market})`],
    ['Yön', SIDE_TEXT[request.side]],
    ['Adet', formatQuantity(request.quantity)],
    ['Fiyat', price],
    [
      'Tahmini tutar',
      unitPrice === null ? EMPTY_VALUE : formatMoney(unitPrice * request.quantity, instrument.currency),
    ],
    ['Para birimi', instrument.currency],
    ['Geçerlilik', TIF_TEXT[request.tif]],
  ];
  return (
    <DialogShell
      title={`${SIDE_TEXT[request.side]} emrini onayla`}
      onClose={busy ? () => undefined : onClose}
    >
      <form
        method="dialog"
        className={dialog.body}
        onSubmit={(event) => {
          event.preventDefault();
          if (!busy) onConfirm();
        }}
      >
        <dl className={styles.confirmList}>
          {rows.map(([label, value]) => (
            <div key={label}>
              <dt>{label}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
        <p className={dialog.message}>Sanal hesapta işlem görür; gerçek bir aracı kuruma emir gitmez.</p>
        {message && (
          <p className={state.phase === 'refused' ? styles.warning : styles.status} role="status">
            {message}
          </p>
        )}
        <div className={dialog.actions}>
          <button
            type="button"
            className={[button.ghost, button.compact].join(' ')}
            onClick={onClose}
            disabled={busy}
          >
            {state.phase === 'refused' || state.phase === 'unknown' ? 'Kapat' : 'Vazgeç'}
          </button>
          {state.phase !== 'refused' && state.phase !== 'unknown' && (
            <button
              type="submit"
              className={[button.primary, button.compact].join(' ')}
              disabled={busy}
              autoFocus
            >
              {busy ? 'Gönderiliyor…' : 'Onayla ve gönder'}
            </button>
          )}
        </div>
      </form>
    </DialogShell>
  );
}
