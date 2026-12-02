import { useEffect, useRef, type ReactNode } from 'react';
import button from './button.module.css';
import styles from './Dialog.module.css';

interface DialogShellProps {
  title: string;
  onClose: () => void;
  children: ReactNode;
  wide?: boolean;
}

// A native modal dialog: focus is trapped and Escape closes it without custom key handling.
export function DialogShell({ title, onClose, children, wide = false }: DialogShellProps) {
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    dialog.current?.showModal();
  }, []);
  return (
    <dialog
      ref={dialog}
      className={styles.dialog}
      data-wide={wide || undefined}
      aria-label={title}
      onClose={onClose}
    >
      <h2 className={styles.title}>{title}</h2>
      {children}
    </dialog>
  );
}

interface PromptDialogProps {
  title: string;
  label: string;
  initialValue: string;
  confirmLabel: string;
  maxLength: number;
  onConfirm: (value: string) => void;
  onClose: () => void;
}

export function PromptDialog({
  title,
  label,
  initialValue,
  confirmLabel,
  maxLength,
  onConfirm,
  onClose,
}: PromptDialogProps) {
  return (
    <DialogShell title={title} onClose={onClose}>
      <form
        method="dialog"
        className={styles.body}
        onSubmit={(event) => {
          const value = new FormData(event.currentTarget).get('value');
          if (typeof value === 'string' && value.trim()) onConfirm(value.trim());
        }}
      >
        <label className={styles.field}>
          <span>{label}</span>
          <input
            name="value"
            className={styles.input}
            defaultValue={initialValue}
            maxLength={maxLength}
            required
            autoFocus
          />
        </label>
        <div className={styles.actions}>
          <button type="button" className={[button.ghost, button.compact].join(' ')} onClick={onClose}>
            Vazgeç
          </button>
          <button type="submit" className={[button.primary, button.compact].join(' ')}>
            {confirmLabel}
          </button>
        </div>
      </form>
    </DialogShell>
  );
}

interface ConfirmDialogProps {
  title: string;
  message: string;
  confirmLabel: string;
  onConfirm: () => void;
  onClose: () => void;
}

export function ConfirmDialog({ title, message, confirmLabel, onConfirm, onClose }: ConfirmDialogProps) {
  return (
    <DialogShell title={title} onClose={onClose}>
      <form method="dialog" className={styles.body} onSubmit={onConfirm}>
        <p className={styles.message}>{message}</p>
        <div className={styles.actions}>
          <button
            type="button"
            className={[button.ghost, button.compact].join(' ')}
            onClick={onClose}
            autoFocus
          >
            Vazgeç
          </button>
          <button type="submit" className={[button.danger, button.compact].join(' ')}>
            {confirmLabel}
          </button>
        </div>
      </form>
    </DialogShell>
  );
}
