import { useState } from 'react';
import { ApiError } from '../api/client';
import { DialogShell } from '../ui/Dialog';
import button from '../ui/button.module.css';
import dialog from '../ui/Dialog.module.css';
import { timeText, useBackfillEstimate, useRequestBackfill } from './api';

interface BackfillButtonProps {
  instrumentId: string;
  interval: string;
}

/**
 * The only way a chart asks for provider history. Opening a chart, refreshing or reconnecting never
 * does; the user presses this, sees the remaining budget and the estimated requests, and confirms.
 */
export function BackfillButton({ instrumentId, interval }: BackfillButtonProps) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button
        type="button"
        className={[button.ghost, button.compact].join(' ')}
        onClick={() => {
          setOpen(true);
        }}
      >
        Eksik geçmişi yükle
      </button>
      {open && (
        <BackfillDialog
          instrumentId={instrumentId}
          interval={interval}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </>
  );
}

function blockedReason(reason: string | null): string {
  switch (reason) {
    case 'budget_exhausted':
      return 'Bütçe tükendi.';
    case 'user_quota':
      return 'Son 24 saatteki geçmiş yükleme hakkını kullandın; biraz sonra tekrar dene.';
    case 'shared_quota':
      return 'Son 24 saatte tüm kullanıcılara ayrılan geçmiş yükleme payı doldu; daha sonra tekrar dene.';
    default:
      return 'Gerçek ABD verisi bu modda kapalı.';
  }
}

function BackfillDialog({ instrumentId, interval, onClose }: BackfillButtonProps & { onClose: () => void }) {
  const estimate = useBackfillEstimate(instrumentId, interval, true);
  const request = useRequestBackfill();
  const data = estimate.data;
  const covered = data?.estimatedRequests === 0;
  const blocked = data?.available === false;
  const why = blocked ? blockedReason(data.reason) : null;
  const failed = request.error instanceof ApiError ? request.error.message : null;

  return (
    <DialogShell title="Eksik geçmişi yükle" onClose={onClose}>
      <div className={dialog.body}>
        {estimate.isPending && <p className={dialog.message}>Tahmin hesaplanıyor…</p>}
        {data && (
          <p className={dialog.message}>
            {covered
              ? 'Bu aralık zaten yüklü; istek gönderilmez.'
              : `${data.interval === '1d' ? 'Son 2 yılın günlük' : 'Son 5 işlem gününün dakikalık'} barları istenecek ` +
                `(${timeText(data.missingFrom)} ile ${timeText(data.missingTo)} arası). Tahmini istek: ${String(data.estimatedRequests)}, ` +
                `en çok ${String(data.maxRequests)}. Kalan bütçe: ${String(data.remaining ?? 0)}.`}
            {data.lastRunStatus === 'partial' && ' Önceki yükleme kısmen tamamlandı.'}
          </p>
        )}
        <p className={dialog.message} role="status">
          {why ??
            failed ??
            (request.isSuccess ? 'İstek gönderildi; geçmiş hazır olunca grafik yenilenir.' : '')}
        </p>
        <div className={dialog.actions}>
          <button type="button" className={[button.ghost, button.compact].join(' ')} onClick={onClose}>
            Vazgeç
          </button>
          <button
            type="button"
            className={[button.primary, button.compact].join(' ')}
            disabled={!data || covered || blocked || request.isPending || request.isSuccess}
            onClick={() => {
              request.mutate({ instrumentId, interval });
            }}
          >
            Onayla ve yükle
          </button>
        </div>
      </div>
    </DialogShell>
  );
}
