import styles from './Landing.module.css';

// plan-00 §11: every price surface carries one of these labels, in words.
const LABELS = [
  { name: 'Canlı IEX', detail: 'ABD hisseleri, Alpaca IEX akışından anlık.' },
  {
    name: 'Periyodik BIST verisi',
    detail: 'Belirli aralıklarla alınan anlık görüntü; veri ve istek saati ayrı yazar.',
  },
  { name: 'Sentetik', detail: 'Uygulamanın kendi ürettiği, gerçeğe benzeyen akış. Denemek için.' },
  { name: 'Gecikmiş', detail: 'Son veri beş saniyeden eski.' },
  { name: 'Seans kapalı', detail: 'Piyasa işlem saatleri dışında.' },
  { name: 'Bağlantı koptu', detail: 'Akış kesildi; ekrandaki son değerler bayat olabilir.' },
  { name: 'Veri yok', detail: 'Bu sembol için henüz veri gelmedi.' },
  { name: 'Bütçe tükendi', detail: 'Sağlayıcı istek kotası doldu; son kayıt ve saati gösterilir.' },
];

export function DataTruth() {
  return (
    <section id="veri" className={styles.truth} aria-labelledby="truth-title">
      <div className={styles.truthText}>
        <h2 id="truth-title" className={styles.sectionTitle}>
          Verinin nereden geldiği her zaman yazar.
        </h2>
        <p className={styles.sectionLead}>
          Gecikmiş bir fiyat canlı gibi görünmez. Her grafik ve liste, gösterdiği verinin kaynağını ve
          tazeliğini renkle değil sözle söyler.
        </p>
      </div>
      <dl className={styles.labels}>
        {LABELS.map((label) => (
          <div key={label.name} className={styles.label}>
            <dt>{label.name}</dt>
            <dd>{label.detail}</dd>
          </div>
        ))}
      </dl>
    </section>
  );
}
