import { useState } from 'react';
import { ApiError } from '../../../api/client';
import {
  ALERT_CONDITIONS,
  CONDITION_TEXT,
  REARM_MODES,
  useCreateAlert,
  type AlertCondition,
  type RearmMode,
} from '../../../alerts/api';
import { formatPrice } from '../../../live/format';
import { notify } from '../../../notices/noticeStore';
import button from '../../../ui/button.module.css';
import { DialogShell } from '../../../ui/Dialog';
import dialog from '../../../ui/Dialog.module.css';

export interface AlertDraft {
  instrumentId: string;
  symbol: string;
  price: number;
  /** The last close, so the default direction is the one the price has to travel to reach the line. */
  lastPrice: number | null;
}

const REARM_TEXT: Record<RearmMode, string> = { once: 'Bir kez', auto: 'Otomatik yeniden kur' };
const DEFAULT_COOLDOWN_SECONDS = 300;

/** plan-06 §1: the chart only drafts the alert; nothing is created until this dialog is confirmed. */
export function AlertDraftDialog({ draft, onClose }: { draft: AlertDraft; onClose: () => void }) {
  const create = useCreateAlert();
  const [condition, setCondition] = useState<AlertCondition>(
    draft.lastPrice !== null && draft.lastPrice > draft.price ? 'crosses_below' : 'crosses_above',
  );
  const [rearm, setRearm] = useState<RearmMode>('once');
  const threshold = Number(draft.price.toFixed(4));

  const confirm = () => {
    create.mutate(
      {
        instrumentId: draft.instrumentId,
        condition,
        threshold,
        rearm,
        cooldownSeconds: DEFAULT_COOLDOWN_SECONDS,
      },
      {
        onSuccess: () => {
          notify('info', `${draft.symbol} için ${formatPrice(String(threshold))} alarmı kuruldu.`);
          onClose();
        },
      },
    );
  };

  const error =
    create.error instanceof ApiError ? create.error.message : create.error ? 'Alarm kurulamadı.' : null;
  return (
    <DialogShell title={`${draft.symbol} ${formatPrice(String(threshold))} alarmı`} onClose={onClose}>
      <form
        method="dialog"
        className={dialog.body}
        onSubmit={(event) => {
          event.preventDefault();
          if (!create.isPending) confirm();
        }}
      >
        <label className={dialog.field}>
          Koşul
          <select
            className={dialog.input}
            value={condition}
            onChange={(event) => {
              setCondition(event.target.value as AlertCondition);
            }}
          >
            {ALERT_CONDITIONS.map((value) => (
              <option key={value} value={value}>
                {CONDITION_TEXT[value]}
              </option>
            ))}
          </select>
        </label>
        <label className={dialog.field}>
          Tekrar
          <select
            className={dialog.input}
            value={rearm}
            onChange={(event) => {
              setRearm(event.target.value as RearmMode);
            }}
          >
            {REARM_MODES.map((value) => (
              <option key={value} value={value}>
                {REARM_TEXT[value]}
              </option>
            ))}
          </select>
        </label>
        <p className={dialog.message}>
          {rearm === 'auto'
            ? `Tetiklendikten ${String(DEFAULT_COOLDOWN_SECONDS / 60)} dk sonra, fiyat eşiğin öbür tarafına geçince yeniden kurulur.`
            : 'Tetiklenince durur; Alarmlar panelinden yeniden kurulabilir.'}
        </p>
        {error && (
          <p className={dialog.message} role="alert">
            {error}
          </p>
        )}
        <div className={dialog.actions}>
          <button type="button" className={[button.ghost, button.compact].join(' ')} onClick={onClose}>
            Vazgeç
          </button>
          <button
            type="submit"
            className={[button.primary, button.compact].join(' ')}
            disabled={create.isPending}
            autoFocus
          >
            {create.isPending ? 'Kuruluyor…' : 'Alarmı kur'}
          </button>
        </div>
      </form>
    </DialogShell>
  );
}
