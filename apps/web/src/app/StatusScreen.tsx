import { Brand } from '../ui/Brand';
import button from '../ui/button.module.css';
import styles from './StatusScreen.module.css';

interface StatusScreenProps {
  message: string;
  action?: { label: string; onClick: () => void };
}

export function StatusScreen({ message, action }: StatusScreenProps) {
  return (
    <main className={styles.screen} aria-busy={action ? undefined : true}>
      <Brand />
      <p role={action ? 'alert' : 'status'} className={styles.message}>
        {message}
      </p>
      {action && (
        <button type="button" className={button.ghost} onClick={action.onClick}>
          {action.label}
        </button>
      )}
    </main>
  );
}
