import { EMPTY_VALUE } from '../live/format';
import { ApiError } from '../api/client';
import { reasonLabel } from '../live/messages';
import { DialogShell } from '../ui/Dialog';
import button from '../ui/button.module.css';
import { timeText, useProviders, useRefreshBist, type ProviderStatus } from './api';
import styles from './DataSources.module.css';

const PROVIDER_NAMES: Record<string, string> = { apinoktam: 'apinoktam (BIST)', alpaca: 'Alpaca IEX (ABD)' };
const MODE_LABELS: Record<string, string> = { apinoktam: 'Periyodik BIST verisi', alpaca: 'Canlı IEX' };

interface DataSourcesDialogProps {
  isAdmin: boolean;
  onClose: () => void;
}

/** plan-05 §5 "Veri kaynakları": mode, remaining budget, last data, last error and live symbols per provider. */
export function DataSourcesDialog({ isAdmin, onClose }: DataSourcesDialogProps) {
  const providers = useProviders();
  return (
    <DialogShell title="Veri kaynakları" onClose={onClose} wide>
      <div className={styles.body}>
        {providers.isPending && <p className={styles.note}>Yükleniyor…</p>}
        {providers.isError && <p className={styles.note}>Durum okunamadı.</p>}
        {providers.data && (
          <>
            <p className={styles.note}>
              Çalışma modu:{' '}
              <strong>{providers.data.mode === 'live' ? 'Gerçek sağlayıcı' : 'Sentetik'}</strong>
            </p>
            {providers.data.providers.map((provider) => (
              <ProviderCard key={provider.provider} provider={provider} isAdmin={isAdmin} />
            ))}
          </>
        )}
        <p className={styles.note}>
          Kalan bütçe bu uygulamanın kendi sayacıdır (sağlayıcı başına toplam 500 istek); sağlayıcı panelinde
          görünen krediyle aynı değildir.
        </p>
        <div className={styles.actions}>
          <button type="button" className={[button.ghost, button.compact].join(' ')} onClick={onClose}>
            Kapat
          </button>
        </div>
      </div>
    </DialogShell>
  );
}

function ProviderCard({ provider, isAdmin }: { provider: ProviderStatus; isAdmin: boolean }) {
  const remaining = provider.remaining ?? 0;
  const exhausted = provider.requestLimit !== null && remaining <= 0;
  return (
    <section className={styles.card} aria-label={PROVIDER_NAMES[provider.provider] ?? provider.provider}>
      <h3 className={styles.name}>{PROVIDER_NAMES[provider.provider] ?? provider.provider}</h3>
      <dl className={styles.facts}>
        <dt>Mod</dt>
        <dd>{provider.active ? MODE_LABELS[provider.provider] : 'Kullanılmıyor (sentetik)'}</dd>
        <dt>Kalan bütçe</dt>
        <dd data-exhausted={exhausted || undefined}>
          {provider.requestLimit === null
            ? EMPTY_VALUE
            : `${String(remaining)} / ${String(provider.requestLimit)}`}
          {exhausted && ', bütçe tükendi'}
        </dd>
        <dt>Son başarılı veri</dt>
        <dd>{timeText(provider.lastDataAt ?? provider.lastSuccessAt)}</dd>
        <dt>Son başarılı istek</dt>
        <dd>{timeText(provider.lastSuccessAt)}</dd>
        <dt>Son hata</dt>
        <dd>
          {provider.reason
            ? `${reasonLabel(provider.reason)} (${timeText(provider.lastErrorAt)})`
            : EMPTY_VALUE}
        </dd>
        {provider.provider === 'alpaca' && (
          <>
            <dt>Canlı sembol</dt>
            <dd>{`${String(provider.liveSymbols ?? 0)}/${String(provider.liveLimit ?? 30)}`}</dd>
          </>
        )}
      </dl>
      {provider.provider === 'apinoktam' && isAdmin && provider.active && <RefreshBist provider={provider} />}
    </section>
  );
}

function RefreshBist({ provider }: { provider: ProviderStatus }) {
  const refresh = useRefreshBist();
  const blocked =
    (provider.remaining ?? 0) <= 0 || provider.status === 'disabled' || provider.status === 'circuit_open';
  const why =
    (provider.remaining ?? 0) <= 0
      ? 'Bütçe tükendi.'
      : blocked
        ? `Sağlayıcı şu an kullanılamıyor: ${reasonLabel(provider.reason)}.`
        : null;
  const failed = refresh.error instanceof ApiError ? refresh.error.message : null;
  return (
    <div className={styles.refresh}>
      <button
        type="button"
        className={[button.primary, button.compact].join(' ')}
        disabled={blocked || refresh.isPending}
        onClick={() => {
          refresh.mutate();
        }}
      >
        Şimdi yenile (1 istek)
      </button>
      <span className={styles.hint} role="status">
        {why ??
          failed ??
          (refresh.isSuccess
            ? 'Yenileme isteği gönderildi.'
            : 'Son 60 saniyede yenilendiyse mevcut veri kullanılır.')}
      </span>
    </div>
  );
}
