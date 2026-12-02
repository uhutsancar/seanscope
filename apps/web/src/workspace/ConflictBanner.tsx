import button from '../ui/button.module.css';
import type { Workspace } from './api';
import styles from './ConflictBanner.module.css';
import { layoutShapeSchema } from './layout/serialized';
import { panelCatalog } from './panels/catalog';
import { isPanelType } from './panels/settings';

const timeFormat = new Intl.DateTimeFormat('tr-TR', {
  dateStyle: 'short',
  timeStyle: 'medium',
  timeZone: 'Europe/Istanbul',
});

function describeLayout(layout: unknown): string {
  const parsed = layoutShapeSchema.safeParse(layout);
  if (!parsed.success) return 'varsayılan yerleşim';
  const counts = new Map<string, number>();
  for (const panel of Object.values(parsed.data.panels)) {
    const type = panel.contentComponent;
    const title = isPanelType(type) ? panelCatalog[type].title : 'bilinmeyen panel';
    counts.set(title, (counts.get(title) ?? 0) + 1);
  }
  const parts = [...counts].map(([title, count]) => (count > 1 ? `${title} ×${String(count)}` : title));
  return `${String(Object.keys(parsed.data.panels).length)} panel (${parts.join(', ')})`;
}

interface ConflictBannerProps {
  conflict: Workspace;
  onLoadServer: () => void;
  onOverwrite: () => void;
}

// Inline rather than modal: the user may want to look at their own board before choosing which one wins.
export function ConflictBanner({ conflict, onLoadServer, onOverwrite }: ConflictBannerProps) {
  return (
    <div
      className={styles.banner}
      role="alert"
      aria-labelledby="conflict-title"
      aria-describedby="conflict-detail"
    >
      <div className={styles.text}>
        <p id="conflict-title" className={styles.title}>
          Bu çalışma alanı başka bir sekmede değişti
        </p>
        <p id="conflict-detail" className={styles.detail}>
          Son değişikliklerin kaydedilmedi. Sunucudaki sürüm {conflict.version},{' '}
          {timeFormat.format(new Date(conflict.updatedAt))}: {describeLayout(conflict.layout)}.
        </p>
      </div>
      <div className={styles.actions}>
        <button type="button" className={[button.primary, button.compact].join(' ')} onClick={onLoadServer}>
          Sunucudakini yükle
        </button>
        <button type="button" className={[button.ghost, button.compact].join(' ')} onClick={onOverwrite}>
          Benimkiyle üzerine yaz
        </button>
      </div>
    </div>
  );
}
