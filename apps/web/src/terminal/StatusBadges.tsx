import { CONNECTION_LABELS, useConnectionState } from '../live/feedStatus';
import type { SaveStatus } from '../workspace/layout/layoutSaver';
import { useWorkspaceSession } from '../workspace/session';
import styles from './TopBar.module.css';

/** The live connection's state in words; announced politely so a drop is heard, not only seen. */
export function ConnectionBadge() {
  const state = useConnectionState();
  return (
    <span className={styles.badge} data-connection={state} role="status" aria-live="polite">
      <span className="visually-hidden">Bağlantı durumu: </span>
      {CONNECTION_LABELS[state]}
    </span>
  );
}

const SAVE_LABELS: Record<SaveStatus, string> = {
  idle: 'Düzen kayıtlı',
  pending: 'Kaydedilecek',
  saving: 'Kaydediliyor…',
  error: 'Kaydedilemedi',
  conflict: 'Kayıt durdu: çakışma',
};

export function SaveIndicator() {
  const status = useWorkspaceSession((state) => state.save.status);
  const retry = useWorkspaceSession((state) => state.workspaceCommands?.retrySave);
  return (
    <span className={styles.save} data-status={status} role="status" aria-live="polite">
      <span className={status === 'error' || status === 'conflict' ? undefined : styles.saveText}>
        {SAVE_LABELS[status]}
      </span>
      {status === 'error' && retry && (
        <button type="button" className={styles.retry} onClick={retry}>
          Tekrar dene
        </button>
      )}
    </span>
  );
}
