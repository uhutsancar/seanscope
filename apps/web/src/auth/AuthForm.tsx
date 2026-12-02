import { useRef, useState, type SubmitEvent } from 'react';
import button from '../ui/button.module.css';
import { TextField } from '../ui/TextField';
import styles from './AuthForm.module.css';
import {
  formErrorMessage,
  MIN_PASSWORD_LENGTH,
  serverFieldErrors,
  validateCredentials,
  type FieldErrors,
} from './messages';
import { useSignIn, type AuthMode } from './session';

const SUBMIT_LABELS: Record<AuthMode, { idle: string; pending: string }> = {
  login: { idle: 'Giriş yap', pending: 'Giriş yapılıyor…' },
  register: { idle: 'Hesap oluştur', pending: 'Hesap oluşturuluyor…' },
};

const textOf = (value: FormDataEntryValue | null) => (typeof value === 'string' ? value : '');

export function AuthForm({ mode }: { mode: AuthMode }) {
  const signIn = useSignIn(mode);
  const [clientErrors, setClientErrors] = useState<FieldErrors>({});
  const [passwordVisible, setPasswordVisible] = useState(false);
  const emailRef = useRef<HTMLInputElement>(null);
  const passwordRef = useRef<HTMLInputElement>(null);

  const serverErrors = serverFieldErrors(signIn.error);
  const errors = { ...serverErrors, ...clientErrors };
  const hasServerFieldErrors = Boolean(serverErrors.email ?? serverErrors.password);
  const formError = signIn.error && !hasServerFieldErrors ? formErrorMessage(signIn.error) : null;
  const labels = SUBMIT_LABELS[mode];

  function handleSubmit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const email = textOf(data.get('email')).trim();
    const password = textOf(data.get('password'));
    const found = validateCredentials(email, password, mode === 'register');
    setClientErrors(found);
    if (found.email ?? found.password) {
      (found.email ? emailRef : passwordRef).current?.focus();
      return;
    }
    signIn.mutate({ email, password });
  }

  return (
    <form className={styles.form} onSubmit={handleSubmit} noValidate>
      <TextField
        ref={emailRef}
        id="email"
        name="email"
        label="E-posta"
        type="email"
        inputMode="email"
        autoComplete={mode === 'login' ? 'username' : 'email'}
        autoCapitalize="none"
        spellCheck={false}
        placeholder="ad@ornek.com"
        error={errors.email}
      />
      <TextField
        ref={passwordRef}
        id="password"
        name="password"
        label="Parola"
        type={passwordVisible ? 'text' : 'password'}
        autoComplete={mode === 'login' ? 'current-password' : 'new-password'}
        error={errors.password}
        hint={mode === 'register' ? `En az ${String(MIN_PASSWORD_LENGTH)} karakter.` : undefined}
        trailing={
          <button
            type="button"
            className={styles.reveal}
            aria-controls="password"
            onClick={() => {
              setPasswordVisible((visible) => !visible);
            }}
          >
            {passwordVisible ? 'Gizle' : 'Göster'}
          </button>
        }
      />
      {formError && (
        <p className={styles.formError} role="alert">
          {formError}
        </p>
      )}
      <button type="submit" className={[button.pill, styles.submit].join(' ')} disabled={signIn.isPending}>
        {signIn.isPending ? labels.pending : labels.idle}
      </button>
    </form>
  );
}
