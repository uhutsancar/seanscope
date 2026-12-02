import { CONDITION_TEXT, useAlerts, useDeleteAlert, useUpdateAlert, type PriceAlert } from '../../alerts/api';
import { EMPTY_VALUE, formatPrice } from '../../live/format';
import button from '../../ui/button.module.css';
import styles from './AccountPanels.module.css';
import { AccountTable, Cell, SymbolCell, type Column } from './account/AccountTable';
import { formatTime, numeric } from './account/format';
import { PanelFrame } from './PanelParts';
import type { PanelProps } from './types';

const COLUMNS: Column[] = [
  { label: 'Sembol' },
  { label: 'Koşul' },
  numeric('Eşik'),
  { label: 'Tekrar' },
  { label: 'Durum' },
  numeric('Son tetiklenme'),
  { label: 'İşlem' },
];

const STATE_TEXT: Record<PriceAlert['state'], string> = {
  armed: 'Kurulu',
  triggered: 'Tetiklendi',
  disabled: 'Kapalı',
};

export function AlertsPanel({ title }: PanelProps<'alerts'>) {
  const alerts = useAlerts();
  const rows = alerts.data ?? [];
  return (
    <PanelFrame label={title}>
      <AccountTable
        caption="Fiyat alarmları"
        columns={COLUMNS}
        empty="Kurulu alarm yok"
        emptyHint="Grafikte sağ tıklayıp “Bu fiyata alarm kur” seçeneğiyle alarm ekleyin."
        rows={rows.length}
        loading={alerts.isPending}
        failed={alerts.isError}
      >
        {rows.map((alert) => (
          <AlertRow key={alert.id} alert={alert} />
        ))}
      </AccountTable>
    </PanelFrame>
  );
}

function AlertRow({ alert }: { alert: PriceAlert }) {
  const update = useUpdateAlert();
  const remove = useDeleteAlert();
  const busy = update.isPending || remove.isPending;
  const armed = alert.state === 'armed';
  return (
    <tr>
      <SymbolCell instrumentId={alert.instrumentId} />
      <Cell>{CONDITION_TEXT[alert.condition]}</Cell>
      <Cell isNumeric>{formatPrice(String(alert.threshold))}</Cell>
      <Cell>{alert.rearm === 'auto' ? `Otomatik (${String(alert.cooldownSeconds)} sn)` : 'Bir kez'}</Cell>
      <Cell>
        <span data-state={alert.state}>{STATE_TEXT[alert.state]}</span>
      </Cell>
      <Cell isNumeric>{alert.lastTriggeredAt ? formatTime(alert.lastTriggeredAt) : EMPTY_VALUE}</Cell>
      <Cell>
        <button
          type="button"
          className={[button.ghost, button.compact, styles.cancel].join(' ')}
          disabled={busy}
          onClick={() => {
            update.mutate({ id: alert.id, change: { state: armed ? 'disabled' : 'armed' } });
          }}
        >
          {armed ? 'Kapat' : 'Yeniden kur'}
        </button>
        <button
          type="button"
          className={[button.ghost, button.compact, styles.cancel].join(' ')}
          disabled={busy}
          aria-label={`${CONDITION_TEXT[alert.condition]} ${String(alert.threshold)} alarmını sil`}
          onClick={() => {
            remove.mutate(alert.id);
          }}
        >
          Sil
        </button>
      </Cell>
    </tr>
  );
}
