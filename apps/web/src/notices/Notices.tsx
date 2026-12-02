import { Icon } from '../ui/Icon';
import { useNotices } from './noticeStore';
import styles from './Notices.module.css';

export function Notices() {
  const notices = useNotices((state) => state.notices);
  const dismiss = useNotices((state) => state.dismiss);
  return (
    <div className={styles.region} role="status" aria-live="polite" aria-label="Bildirimler">
      {notices.map((notice) => (
        <div key={notice.id} className={styles.notice} data-tone={notice.tone}>
          <p className={styles.message}>{notice.message}</p>
          <button
            type="button"
            className={styles.close}
            aria-label="Bildirimi kapat"
            onClick={() => {
              dismiss(notice.id);
            }}
          >
            <Icon name="close" />
          </button>
        </div>
      ))}
    </div>
  );
}
