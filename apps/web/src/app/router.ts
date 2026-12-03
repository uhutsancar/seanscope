import { useSyncExternalStore } from 'react';

const listeners = new Set<() => void>();

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  window.addEventListener('popstate', listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('popstate', listener);
  };
}

const currentPath = () => `${window.location.pathname}${window.location.search}`;

export function navigate(path: string, options: { replace?: boolean } = {}): void {
  if (currentPath() === path) return;
  if (options.replace) window.history.replaceState(null, '', path);
  else window.history.pushState(null, '', path);
  listeners.forEach((listener) => {
    listener();
  });
}

/** Path plus query, as one string so the snapshot stays referentially stable between renders. */
export function useLocationPath(): string {
  return useSyncExternalStore(subscribe, currentPath);
}

export type Route =
  | { kind: 'home' }
  | { kind: 'auth'; mode: 'login' | 'register' }
  | { kind: 'dashboard'; workspaceId: string | null }
  | { kind: 'unknown' };

export const paths = {
  home: '/',
  login: '/login',
  register: '/register',
  dashboard: (workspaceId?: string) => (workspaceId ? `/dashboard/${workspaceId}` : '/dashboard'),
};

export function parseRoute(location: string): Route {
  const pathname = new URL(location, window.location.origin).pathname.replace(/\/+$/, '') || '/';
  if (pathname === '/') return { kind: 'home' };
  if (pathname === paths.login) return { kind: 'auth', mode: 'login' };
  if (pathname === paths.register) return { kind: 'auth', mode: 'register' };
  const dashboard = /^\/dashboard(?:\/([^/]+))?$/.exec(pathname);
  if (dashboard)
    return { kind: 'dashboard', workspaceId: dashboard[1] ? decodeURIComponent(dashboard[1]) : null };
  return { kind: 'unknown' };
}

/** Only in-app dashboard paths are honoured as a post-login target, so `next` can never send a user elsewhere. */
export function safeNext(location: string): string {
  const next = new URL(location, window.location.origin).searchParams.get('next');
  return next && /^\/dashboard(\/[\w-]+)?$/.test(next) ? next : paths.dashboard();
}

/** Why the sign-in page was opened, when it was not the user's own choice. */
export type LoginReason = 'session_ended';

export const loginFor = (target: string, reason?: LoginReason) =>
  `${paths.login}?${new URLSearchParams({ next: target, ...(reason && { reason }) }).toString()}`;

export function loginReason(location: string): LoginReason | null {
  const reason = new URL(location, window.location.origin).searchParams.get('reason');
  return reason === 'session_ended' ? reason : null;
}
