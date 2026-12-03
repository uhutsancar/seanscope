import { AppLink } from '../app/AppLink';
import { loginReason, paths, useLocationPath } from '../app/router';
import { SessionClock } from '../showcase/SessionClock';
import { Brand } from '../ui/Brand';
import { AuthForm } from './AuthForm';
import styles from './AuthPage.module.css';
import type { AuthMode } from './session';

const COPY: Record<AuthMode, { title: string; lead: string; prompt: string; link: string; href: string }> = {
  login: {
    title: 'Oturum aç',
    lead: 'Çalışma alanın kaldığın düzende seni bekliyor.',
    prompt: 'Hesabın yok mu?',
    link: 'Hesap oluştur',
    href: paths.register,
  },
  register: {
    title: 'Hesap oluştur',
    lead: 'E-posta adresin kullanıcı adın olur. Hesabı oluşturduğunda oturumun açılır.',
    prompt: 'Zaten hesabın var mı?',
    link: 'Oturum aç',
    href: paths.login,
  },
};

const FACTS = [
  { title: 'Panelleri sen yerleştir', body: 'Sürükle, böl, sekmele; düzen hesabınla kaydedilir.' },
  { title: 'Bağlantı grupları', body: 'Bir sembol seç, aynı gruptaki paneller takip etsin.' },
  { title: 'Sanal emir', body: 'Gerçek para yok; kurallar gerçek seans saatlerine uyar.' },
];

export function AuthPage({ mode }: { mode: AuthMode }) {
  const copy = COPY[mode];
  const location = useLocationPath();
  const ended = mode === 'login' && loginReason(location) === 'session_ended';
  return (
    <div className={styles.page}>
      <div className={styles.pane}>
        <header>
          <AppLink href={paths.home} className={styles.brandLink} aria-label="Seanscope ana sayfa">
            <Brand size="lg" />
          </AppLink>
        </header>
        <main className={styles.main}>
          <section aria-labelledby="auth-title">
            <h1 id="auth-title" className={styles.title}>
              {copy.title}
            </h1>
            <p className={styles.lead}>{copy.lead}</p>
            {ended && (
              <p className={styles.notice} role="status">
                Oturumun sona erdi; başka bir cihazdan çıkış yapılmış olabilir. Kaldığın yerden devam etmek
                için yeniden giriş yap.
              </p>
            )}
            <AuthForm key={mode} mode={mode} />
            <p className={styles.switch}>
              {copy.prompt} <AppLink href={copy.href}>{copy.link}</AppLink>
            </p>
          </section>
        </main>
        <footer className={styles.footer}>
          Emirler, bakiye ve pozisyonlar simülasyondur; gerçek para kullanılmaz.
        </footer>
      </div>
      <aside className={styles.showcase} aria-label="Seanscope hakkında">
        <div className={styles.showcaseBody}>
          <h2 className={styles.showcaseTitle}>Bugünün seansları</h2>
          <SessionClock className={styles.clock} />
          <ul className={styles.facts}>
            {FACTS.map((fact) => (
              <li key={fact.title}>
                <strong>{fact.title}</strong>
                <span>{fact.body}</span>
              </li>
            ))}
          </ul>
        </div>
      </aside>
    </div>
  );
}
