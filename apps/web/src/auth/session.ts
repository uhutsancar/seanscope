import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { ApiError, apiRequest, beginSession } from '../api/client';
import { setSessionSignalHandlers } from '../api/sessionSignals';
import { loginFor, navigate, parseRoute, paths } from '../app/router';

const meSchema = z.object({ id: z.string(), email: z.string(), isAdmin: z.boolean().default(false) });

export type Me = z.infer<typeof meSchema>;
export interface Credentials {
  email: string;
  password: string;
}

const SIGN_IN_PATHS = { login: '/api/auth/login', register: '/api/auth/register' } as const;
export type AuthMode = keyof typeof SIGN_IN_PATHS;

/** here: this browser's session only; everywhere: every session of the account, on every device. */
const LOGOUT_PATHS = { here: '/api/auth/logout', everywhere: '/api/auth/logout-everywhere' } as const;
export type LogoutScope = keyof typeof LOGOUT_PATHS;

const meQueryKey = ['me'] as const;

/** Tabs of one browser share the session cookie; each tells the others when it signs in or out. */
const SESSION_CHANNEL = 'seanscope.session';

async function fetchMe(): Promise<Me | null> {
  try {
    return await apiRequest('/api/me', meSchema);
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null;
    throw error;
  }
}

export function useMe() {
  return useQuery({ queryKey: meQueryKey, queryFn: fetchMe, staleTime: Infinity, retry: false });
}

let guarded: { queryClient: QueryClient; channel: BroadcastChannel | null } | null = null;
let checking: Promise<void> | null = null;

/**
 * Everything cached belongs to whoever was signed in: workspaces and watchlists never go stale on their own
 * (staleTime: Infinity) and outlive an unmounted page for five minutes, so without this the next account in the
 * same tab would first see the previous one's workspace names and symbols. The me query itself is kept and set, so
 * the components showing it hear of the change at once.
 */
function startSession(queryClient: QueryClient, me: Me | null, options: { announce: boolean }): void {
  beginSession();
  queryClient.removeQueries({ predicate: (query) => query.queryKey[0] !== meQueryKey[0] });
  queryClient.getMutationCache().clear();
  queryClient.setQueryData(meQueryKey, me);
  if (options.announce) guarded?.channel?.postMessage('changed');
}

/**
 * The server refused this tab's session: signed out on another device or everywhere, expired, or the account is
 * gone. A dashboard goes to the sign-in page, saying why and keeping the way back.
 */
function sessionEnded(queryClient: QueryClient): void {
  // Only a tab that believes it is signed in has lost a session; a 401 on the sign-in form is a wrong password.
  if (!queryClient.getQueryData<Me | null>(meQueryKey)) return;
  const { pathname, search } = window.location;
  if (parseRoute(`${pathname}${search}`).kind === 'dashboard') {
    // Leave the dashboard first, so the signed-out state is not read as a plain "send me to log in".
    navigate(loginFor(pathname, 'session_ended'), { replace: true });
  }
  startSession(queryClient, null, { announce: true });
}

/**
 * Asks the server whether this tab's session still holds (/api/me checks it against the database every time) and
 * follows the answer: a 401 signs the tab out (through the client's 401 signal), another account signed in by
 * another tab is taken over. Failing to ask changes nothing; the caller keeps retrying and asks again.
 */
export function verifySession(): Promise<void> {
  const queryClient = guarded?.queryClient;
  if (!queryClient) return Promise.resolve();
  checking ??= fetchMe()
    .then((me) => {
      const known = queryClient.getQueryData<Me | null>(meQueryKey);
      if (me && me.id !== known?.id) startSession(queryClient, me, { announce: false });
    })
    .catch(() => undefined)
    .finally(() => {
      checking = null;
    });
  return checking;
}

/**
 * Connects the app's one QueryClient to the signals of the HTTP client and the hub connections, and to the other
 * tabs of this browser. Returns the function that undoes it.
 */
export function installSessionGuard(queryClient: QueryClient): () => void {
  const channel = typeof BroadcastChannel === 'function' ? new BroadcastChannel(SESSION_CHANNEL) : null;
  const onMessage = () => void verifySession();
  channel?.addEventListener('message', onMessage);
  guarded = { queryClient, channel };
  setSessionSignalHandlers({
    unauthorized: () => {
      sessionEnded(queryClient);
    },
    connectionLost: () => void verifySession(),
  });
  return () => {
    setSessionSignalHandlers(null);
    channel?.removeEventListener('message', onMessage);
    channel?.close();
    if (guarded?.queryClient === queryClient) guarded = null;
  };
}

export function useSignIn(mode: AuthMode) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (credentials: Credentials) =>
      apiRequest(SIGN_IN_PATHS[mode], meSchema, { method: 'POST', body: credentials }),
    onSuccess: (me) => {
      startSession(queryClient, me, { announce: true });
    },
  });
}

export function useLogout(scope: LogoutScope = 'here') {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => apiRequest(LOGOUT_PATHS[scope], z.undefined(), { method: 'POST' }),
    onSettled: () => {
      // Leave the dashboard first, so the signed-out state is not read as "send me to log in, then back here".
      navigate(paths.login, { replace: true });
      startSession(queryClient, null, { announce: true });
    },
  });
}
