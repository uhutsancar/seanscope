import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { resetCsrfToken } from '../api/client';
import { AuthForm } from './AuthForm';
import type { AuthMode } from './session';

const fetchMock = vi.fn<typeof fetch>();

const json = (status: number, body: unknown, contentType = 'application/json') =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': contentType } });

function renderForm(mode: AuthMode) {
  const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <AuthForm mode={mode} />
    </QueryClientProvider>,
  );
}

function fill(email: string, secret: string) {
  fireEvent.change(screen.getByLabelText('E-posta'), { target: { value: email } });
  fireEvent.change(screen.getByLabelText('Parola'), { target: { value: secret } });
}

beforeEach(() => {
  resetCsrfToken();
  fetchMock.mockReset();
  vi.stubGlobal('fetch', fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('AuthForm', () => {
  it('blocks a short registration password before calling the API', () => {
    renderForm('register');
    fill('ada@example.test', 'short');

    fireEvent.click(screen.getByRole('button', { name: 'Hesap oluştur' }));

    expect(screen.getByText('Parola en az 10 karakter olmalı.')).toBeTruthy();
    expect(screen.getByLabelText('Parola').getAttribute('aria-invalid')).toBe('true');
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('shows the Turkish message for a rejected login without revealing which field was wrong', async () => {
    fetchMock
      .mockResolvedValueOnce(json(200, { token: 'csrf' }))
      .mockResolvedValueOnce(
        json(401, { status: 401, code: 'unauthorized', title: 'x' }, 'application/problem+json'),
      );
    renderForm('login');
    fill('ada@example.test', 'any-password-1');

    fireEvent.click(screen.getByRole('button', { name: 'Giriş yap' }));

    expect((await screen.findByRole('alert')).textContent).toBe('E-posta veya parola hatalı.');
    expect(screen.getByLabelText('E-posta').getAttribute('aria-invalid')).toBeNull();
  });

  it('puts server validation errors next to the matching field', async () => {
    fetchMock.mockResolvedValueOnce(json(200, { token: 'csrf' })).mockResolvedValueOnce(
      json(
        400,
        {
          status: 400,
          code: 'validation_failed',
          errors: { email: ['Bu e-posta adresiyle kayıt oluşturulamıyor.'] },
        },
        'application/problem+json',
      ),
    );
    renderForm('register');
    fill('ada@example.test', 'long-enough-1');

    fireEvent.click(screen.getByRole('button', { name: 'Hesap oluştur' }));

    expect(await screen.findByText('Bu e-posta adresiyle kayıt oluşturulamıyor.')).toBeTruthy();
    expect(screen.queryByRole('alert')).toBeNull();
  });
});
