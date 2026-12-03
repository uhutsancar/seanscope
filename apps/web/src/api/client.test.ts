import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { z } from 'zod';
import { ApiError, apiRequest, beginSession, resetCsrfToken } from './client';
import { setSessionSignalHandlers } from './sessionSignals';

const json = (status: number, body: unknown, contentType = 'application/json') =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': contentType } });

const fetchMock = vi.fn<typeof fetch>();

beforeEach(() => {
  resetCsrfToken();
  fetchMock.mockReset();
  vi.stubGlobal('fetch', fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

const headerOf = (call: number, name: string) =>
  new Headers(fetchMock.mock.calls[call]?.[1]?.headers).get(name);

describe('apiRequest', () => {
  it('fetches a CSRF token once and sends it on state-changing requests', async () => {
    fetchMock
      .mockResolvedValueOnce(json(200, { token: 'csrf-1' }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));

    await apiRequest('/api/auth/logout', z.undefined(), { method: 'POST' });
    await apiRequest('/api/auth/logout', z.undefined(), { method: 'POST' });

    expect(fetchMock.mock.calls.map(([path]) => path)).toEqual([
      '/api/auth/csrf',
      '/api/auth/logout',
      '/api/auth/logout',
    ]);
    expect(headerOf(1, 'X-CSRF-TOKEN')).toBe('csrf-1');
    expect(headerOf(2, 'X-CSRF-TOKEN')).toBe('csrf-1');
  });

  it('does not send a CSRF token on GET', async () => {
    fetchMock.mockResolvedValueOnce(json(200, { id: 'x' }));

    await apiRequest('/api/me', z.object({ id: z.string() }));

    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(headerOf(0, 'X-CSRF-TOKEN')).toBeNull();
  });

  it('turns Problem Details into an ApiError with the stable code', async () => {
    fetchMock.mockResolvedValueOnce(
      json(429, { status: 429, title: 'Çok fazla deneme', code: 'rate_limited' }, 'application/problem+json'),
    );

    const error = await apiRequest('/api/me', z.unknown()).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(429);
    expect((error as ApiError).code).toBe('rate_limited');
  });

  it('drops a rejected CSRF token so the next request fetches a new one', async () => {
    const problem = { status: 403, code: 'csrf_token_invalid' };
    fetchMock
      .mockResolvedValueOnce(json(200, { token: 'stale' }))
      .mockResolvedValueOnce(json(403, problem, 'application/problem+json'))
      .mockResolvedValueOnce(json(200, { token: 'fresh' }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));

    await expect(apiRequest('/api/auth/logout', z.undefined(), { method: 'POST' })).rejects.toBeInstanceOf(
      ApiError,
    );
    await apiRequest('/api/auth/logout', z.undefined(), { method: 'POST' });

    expect(fetchMock.mock.calls.map(([path]) => path)).toEqual([
      '/api/auth/csrf',
      '/api/auth/logout',
      '/api/auth/csrf',
      '/api/auth/logout',
    ]);
    expect(headerOf(3, 'X-CSRF-TOKEN')).toBe('fresh');
  });

  it('signals a 401 of the current session only, whatever the request was', async () => {
    const unauthorized = vi.fn();
    setSessionSignalHandlers({ unauthorized, connectionLost: vi.fn() });
    const problem = () => json(401, { status: 401, code: 'unauthorized' }, 'application/problem+json');
    let late: (response: Response) => void = () => undefined;
    fetchMock
      .mockResolvedValueOnce(problem())
      .mockResolvedValueOnce(
        json(403, { status: 403, code: 'forbidden_resource' }, 'application/problem+json'),
      )
      .mockReturnValueOnce(new Promise((resolve) => (late = resolve)));

    await expect(apiRequest('/api/bars', z.unknown())).rejects.toBeInstanceOf(ApiError);
    await expect(apiRequest('/api/admin', z.unknown())).rejects.toBeInstanceOf(ApiError);
    const sentBefore = apiRequest('/api/quotes', z.unknown());
    beginSession();
    late(problem());
    await expect(sentBefore).rejects.toBeInstanceOf(ApiError);

    expect(unauthorized).toHaveBeenCalledTimes(1);
    setSessionSignalHandlers(null);
  });

  it('rejects a success body that does not match the schema', async () => {
    fetchMock.mockResolvedValueOnce(json(200, { id: 42 }));

    await expect(apiRequest('/api/me', z.object({ id: z.string() }))).rejects.toBeInstanceOf(z.ZodError);
  });
});
