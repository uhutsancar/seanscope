import type { ReactNode } from 'react';
import styles from './Landing.module.css';
import { LayoutVisual, LinkVisual, PopoutVisual } from './FeatureVisuals';

interface Feature {
  id?: string;
  title: string;
  body: string;
  points: string[];
  visual: ReactNode;
}

const FEATURES: Feature[] = [
  {
    id: 'calisma-alani',
    title: 'Panelleri sürükle, böl, sekmele.',
    body: 'Takip listesi, grafik, varlık detayı, emir formu ve hesap tabloları ayrı paneller. İstediğin yere bırak; yerleşim hesabınla kaydedilir ve hangi cihazdan açarsan öyle gelir.',
    points: [
      'Ayrı düzenler için birden çok çalışma alanı',
      'Klavyeyle taşıma ve boyutlandırma',
      'Dar ekranda tek panel, aynı düzen',
    ],
    visual: <LayoutVisual />,
  },
  {
    id: 'baglanti',
    title: 'Bir sembol seç, bağlı paneller takip etsin.',
    body: 'A, B, C ve D gruplarına bağlanan paneller aynı sembole geçer. Periyot paneldedir: biri beş dakikalık, öteki günlük kalır.',
    points: [
      'Renk her zaman harfle birlikte',
      'Bağlantısız panel kendi sembolünü tutar',
      'Sembol değişince emir taslağı temizlenir',
    ],
    visual: <LinkVisual />,
  },
  {
    title: 'İkinci monitörün de çalışsın.',
    body: 'Bir panel grubunu ayrı pencereye al; bağlantı grupları pencereler arasında da çalışır. Tarayıcı pencereyi engellerse panel kaybolmaz, ana ekranda kalır.',
    points: ['Ayrı pencere bilgisi yerleşimle saklanır', 'Eski bir sekme yeni düzenini sessizce ezemez'],
    visual: <PopoutVisual />,
  },
];

export function FeatureRows() {
  return (
    <div className={styles.features}>
      {FEATURES.map((feature, index) => (
        <section
          key={feature.title}
          id={feature.id}
          className={styles.feature}
          data-flip={index % 2 === 1 || undefined}
          aria-labelledby={`feature-${String(index)}`}
        >
          <div className={styles.featureText}>
            <h2 id={`feature-${String(index)}`} className={styles.sectionTitle}>
              {feature.title}
            </h2>
            <p className={styles.sectionLead}>{feature.body}</p>
            <ul className={styles.points}>
              {feature.points.map((point) => (
                <li key={point}>{point}</li>
              ))}
            </ul>
          </div>
          <div className={styles.featureVisual}>{feature.visual}</div>
        </section>
      ))}
    </div>
  );
}
