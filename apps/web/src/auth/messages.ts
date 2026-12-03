import { ApiError } from '../api/client';

export type Field = 'email' | 'password';
export type FieldErrors = Partial<Record<Field, string>>;

export const MIN_PASSWORD_LENGTH = 10;

const INVALID_EMAIL = 'Geçerli bir e-posta adresi gir.';
const MISSING_PASSWORD = 'Parola gir.';
const SHORT_PASSWORD = `Parola en az ${String(MIN_PASSWORD_LENGTH)} karakter olmalı.`;

export function validateCredentials(email: string, password: string, checkPolicy: boolean): FieldErrors {
  const errors: FieldErrors = {};
  if (!/^\S+@\S+$/.test(email.trim())) errors.email = INVALID_EMAIL;
  if (password.length === 0) errors.password = MISSING_PASSWORD;
  else if (checkPolicy && password.length < MIN_PASSWORD_LENGTH) errors.password = SHORT_PASSWORD;
  return errors;
}

export function serverFieldErrors(error: unknown): FieldErrors {
  if (!(error instanceof ApiError) || !error.problem.errors) return {};
  const { email, password } = error.problem.errors;
  return { email: email?.[0], password: password?.[0] };
}

export function formErrorMessage(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Sunucuya ulaşılamadı. Bağlantını kontrol edip tekrar dene.';
  switch (error.code) {
    case 'unauthorized':
      return 'E-posta veya parola hatalı.';
    case 'rate_limited':
      return 'Çok fazla deneme yapıldı. Bir dakika bekleyip tekrar dene.';
    case 'csrf_token_invalid':
      return 'İstek doğrulanamadı. Tekrar dene; sorun sürerse sayfayı yenile.';
    case 'forbidden_resource':
      return 'Bu işlem için yetkin yok.';
    case 'internal_error':
      return 'Sunucuda beklenmeyen bir hata oluştu. Biraz sonra tekrar dene.';
    case 'validation_failed':
      return 'Bilgileri kontrol edip tekrar dene.';
    case 'conflict':
      return 'Bu e-posta ile aynı anda başka bir istek yapıldı. Biraz bekleyip tekrar dene.';
    default:
      return 'Beklenmeyen bir hata oluştu. Biraz sonra tekrar dene.';
  }
}
