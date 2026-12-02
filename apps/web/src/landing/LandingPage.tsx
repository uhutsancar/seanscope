import { AppLink } from '../app/AppLink';
import { paths } from '../app/router';
import type { Me } from '../auth/session';
import { SessionClock } from '../showcase/SessionClock';
import { TerminalPreview } from '../showcase/TerminalPreview';
import button from '../ui/button.module.css';
import { DataTruth } from './DataTruth';
import { FeatureRows } from './FeatureRows';
import styles from './Landing.module.css';
import { LandingFooter } from './LandingFooter';
import { LandingNav } from './LandingNav';

const FACTS = ['40 hisse', '2 piyasa', '5 periyot', '4 bağlantı grubu', '20 panele kadar'];

export function LandingPage({ me }: { me: Me | null }) {
  const primary = me
    ? { href: paths.dashboard(), label: 'Çalışma alanına git' }
    : { href: paths.register, label: 'Ücretsiz hesap oluştur' };

  return (
    <div className={styles.page}>
      <a href="#icerik" className={styles.skip}>
        İçeriğe geç
      </a>
      <LandingNav me={me} />
      <main id="icerik">
        <section className={styles.hero} aria-labelledby="hero-title">
          <h1 id="hero-title" className={styles.heroTitle}>
            Seansın tamamı, <span className={styles.heroBreak}>tek ekranda.</span>
          </h1>
          <p className={styles.heroLead}>
            BIST ve ABD hisselerini aynı çalışma alanında izle. Grafikleri, takip listelerini ve emir formunu
            istediğin gibi yerleştir; emirler sanal, düzen senin.
          </p>
          <div className={styles.heroActions}>
            <AppLink href={primary.href} className={button.pill}>
              {primary.label}
            </AppLink>
            {!me && (
              <AppLink href={paths.login} className={button.pillGhost}>
                Giriş yap
              </AppLink>
            )}
          </div>
          <ul className={styles.facts} aria-label="Kısaca">
            {FACTS.map((fact) => (
              <li key={fact}>{fact}</li>
            ))}
          </ul>
          <div className={styles.stage}>
            <TerminalPreview className={styles.heroPreview} />
          </div>
        </section>

        <FeatureRows />
        <DataTruth />

        <section id="seanslar" className={styles.sessions} aria-labelledby="sessions-title">
          <div className={styles.sessionsText}>
            <h2 id="sessions-title" className={styles.sectionTitle}>
              İki piyasa, tek saat çizgisi.
            </h2>
            <p className={styles.sectionLead}>
              Borsa İstanbul öğleden önce açılır, New York akşamüstü. İkisini aynı çizgide görürsün; seans
              dışındaki kotasyonlar grafikte ayrıca işaretlenir, sanal emirler o saatlerde dolmaz.
            </p>
          </div>
          <SessionClock className={styles.sessionsClock} />
        </section>

        <section className={styles.closing} aria-labelledby="closing-title">
          <h2 id="closing-title" className={styles.closingTitle}>
            Çalışma alanını bugün kur.
          </h2>
          <p className={styles.sectionLead}>
            Hesap e-posta ve paroladan ibaret. Gerçek para, kart ya da aracı kurum yok.
          </p>
          <AppLink href={primary.href} className={button.pill}>
            {primary.label}
          </AppLink>
        </section>
      </main>
      <LandingFooter />
    </div>
  );
}
