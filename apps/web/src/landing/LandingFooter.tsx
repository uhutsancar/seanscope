import { AppLink } from '../app/AppLink';
import { paths } from '../app/router';
import { Brand } from '../ui/Brand';
import styles from './Landing.module.css';

export function LandingFooter() {
  return (
    <footer className={styles.footer}>
      <div className={styles.footerBrand}>
        <Brand />
        <p>BIST ve ABD hisseleri için sanal işlem çalışma alanı.</p>
      </div>
      <nav aria-label="Hesap" className={styles.footerLinks}>
        <AppLink href={paths.login}>Giriş yap</AppLink>
        <AppLink href={paths.register}>Hesap oluştur</AppLink>
      </nav>
      <div className={styles.footerNotes}>
        <p>
          Emirler, bakiye ve pozisyonlar simülasyondur; gerçek para kullanılmaz ve hiçbir aracı kuruma emir
          gönderilmez.
        </p>
        <p>
          Grafikler{' '}
          <a href="https://www.tradingview.com/" target="_blank" rel="noreferrer">
            TradingView
          </a>{' '}
          Lightweight Charts™ kütüphanesiyle çizilir. Burada gösterilen hiçbir şey yatırım tavsiyesi değildir.
        </p>
      </div>
    </footer>
  );
}
