import { QueryClient } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { z } from 'zod';
import { apiRequest, beginSession } from '../api/client';
import { signalConnectionLost } from '../api/sessionSignals';
import { installSessionGuard, verifySession, type Me } from './session';

const fetchMock = vi.fn<typeof fetch>();

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });
const unauthorized = () => json(401, { status: 401, code: 'unauthorized', title: 'Oturum açman gerekiyor.' });

const ada: Me = { id: 'user-ada', email: 'ada@example.test', isAdmin: false };
const grace: Me = { id: 'user-grace', email: 'grace@example.test', isAdmin: false };

let queryClient: QueryClient;
let uninstall: () => void;

const me = () => queryClient.getQueryData<Me | null>(['me']);
const here = () => `${window.location.pathname}${window.location.search}`;

function signedInAs(user: Me | null, path = '/dashboard/w-1') {
  window.history.replaceState(null, '', path);
  queryClient.setQueryData(['me'], user);
  queryClient.setQueryData(['workspaces'], [{ id: 'w-1', name: 'Ana çalışma alanı' }]);
}

beforeEach(() => {
  beginSession();
  fetchMock.mockReset();
  vi.stubGlobal('fetch', fetchMock);
  queryClient = new QueryClient();
  uninstall = installSessionGuard(queryClient);
});

afterEach(() => {
  uninstall();
  queryClient.clear();
  vi.unstubAllGlobals();
  window.history.replaceState(null, '', '/');
});

describe('session guard', () => {
  it('signs the tab out at a 401 and sends a dashboard to sign in, saying why and keeping the way back', async () => {
    signedInAs(ada);
    fetchMock.mockResolvedValueOnce(unauthorized());

    await expect(apiRequest('/api/paper/positions', z.unknown())).rejects.toMatchObject({ status: 401 });

    expect(me()).toBeNull();
    expect(queryClient.getQueryData(['workspaces'])).toBeUndefined();
    expect(here()).toBe(
      `/login?${new URLSearchParams({ next: '/dashboard/w-1', reason: 'session_ended' }).toString()}`,
    );
  });

  it('reads a 401 on the sign-in form as a wrong password, not as an ended session', async () => {
    signedInAs(null, '/login');
    fetchMock.mockResolvedValueOnce(json(200, { token: 'csrf' })).mockResolvedValueOnce(unauthorized());

    await expect(
      apiRequest('/api/auth/login', z.unknown(), { method: 'POST', body: { email: 'a', password: 'b' } }),
    ).rejects.toMatchObject({ status: 401 });

    expect(here()).toBe('/login');
    expect(queryClient.getQueryData(['workspaces'])).toBeDefined();
  });

  it('ignores a 401 answered to a request sent before the session changed', async () => {
    signedInAs(ada);
    let answer: (response: Response) => void = () => undefined;
    fetchMock.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));

    const stale = apiRequest('/api/paper/positions', z.unknown());
    beginSession();
    answer(unauthorized());

    await expect(stale).rejects.toMatchObject({ status: 401 });
    expect(me()).toEqual(ada);
    expect(here()).toBe('/dashboard/w-1');
  });

  it('asks /api/me when a live connection drops, and signs out when the session ended elsewhere', async () => {
    signedInAs(ada);
    fetchMock.mockResolvedValueOnce(unauthorized());

    signalConnectionLost();
    signalConnectionLost();
    await verifySession();

    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls[0]?.[0]).toBe('/api/me');
    expect(me()).toBeNull();
    expect(here()).toContain('reason=session_ended');
  });

  it('keeps the session when the server cannot be asked, so a network failure never signs anyone out', async () => {
    signedInAs(ada);
    fetchMock.mockRejectedValueOnce(new TypeError('Failed to fetch'));

    signalConnectionLost();
    await verifySession();

    expect(me()).toEqual(ada);
    expect(here()).toBe('/dashboard/w-1');
    expect(queryClient.getQueryData(['workspaces'])).toBeDefined();
  });

  it('takes over the account another tab signed in, without the previous one`s cached data', async () => {
    signedInAs(ada);
    fetchMock.mockResolvedValueOnce(json(200, grace));

    await verifySession();

    expect(me()).toEqual(grace);
    expect(queryClient.getQueryData(['workspaces'])).toBeUndefined();
  });

  it('checks the session when another tab of the browser signs in or out', async () => {
    signedInAs(ada);
    fetchMock.mockResolvedValueOnce(unauthorized());
    const otherTab = new BroadcastChannel('seanscope.session');

    otherTab.postMessage('changed');
    await vi.waitFor(() => {
      expect(me()).toBeNull();
    });
    otherTab.close();

    expect(fetchMock.mock.calls[0]?.[0]).toBe('/api/me');
  });
});
