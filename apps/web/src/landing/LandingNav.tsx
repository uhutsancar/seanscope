import { AppLink } from '../app/AppLink';
import { paths } from '../app/router';
import type { Me } from '../auth/session';
import { Brand } from '../ui/Brand';
import button from '../ui/button.module.css';
import styles from './Landing.module.css';

const SECTIONS = [
  { id: 'calisma-alani', label: 'Çalışma alanı' },
  { id: 'baglanti', label: 'Bağlantı grupları' },
  { id: 'veri', label: 'Veri' },
  { id: 'seanslar', label: 'Seanslar' },
];

export function LandingNav({ me }: { me: Me | null }) {
  return (
    <header className={styles.nav}>
      <AppLink href={paths.home} className={styles.navBrand}>
        <Brand size="lg" />
      </AppLink>
      <nav aria-label="Sayfa bölümleri" className={styles.navLinks}>
        {SECTIONS.map((section) => (
          <a key={section.id} href={`#${section.id}`}>
            {section.label}
          </a>
        ))}
      </nav>
      <div className={styles.navActions}>
        {me ? (
          <AppLink href={paths.dashboard()} className={[button.pill, button.compact].join(' ')}>
            Çalışma alanına git
          </AppLink>
        ) : (
          <>
            <AppLink href={paths.login} className={[button.pillGhost, button.compact].join(' ')}>
              Giriş yap
            </AppLink>
            <AppLink
              href={paths.register}
              className={[button.pill, button.compact, styles.navRegister].join(' ')}
            >
              Hesap oluştur
            </AppLink>
          </>
        )}
      </div>
    </header>
  );
}
