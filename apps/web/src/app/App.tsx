import { lazy, Suspense, useEffect } from 'react';
import { AuthPage } from '../auth/AuthPage';
import { useMe, type Me } from '../auth/session';
import { LandingPage } from '../landing/LandingPage';
import { loginFor, navigate, parseRoute, paths, safeNext, useLocationPath, type Route } from './router';
import { StatusScreen } from './StatusScreen';

// The dock (Dockview and every panel) loads only when a signed-in user opens a workspace,
// so the home and sign-in pages stay small.
const TerminalPage = lazy(() =>
  import('../terminal/TerminalPage').then((module) => ({ default: module.TerminalPage })),
);

function redirectFor(route: Route, me: Me | null, location: string): string | null {
  switch (route.kind) {
    case 'auth':
      return me ? safeNext(location) : null;
    case 'dashboard':
      return me ? null : loginFor(new URL(location, window.location.origin).pathname);
    case 'unknown':
      return paths.home;
    case 'home':
      return null;
  }
}

export function App() {
  const me = useMe();
  const location = useLocationPath();
  const route = parseRoute(location);
  const redirect = me.isSuccess ? redirectFor(route, me.data, location) : null;

  useEffect(() => {
    if (redirect) navigate(redirect, { replace: true });
  }, [redirect]);

  if (route.kind === 'home') return <LandingPage me={me.data ?? null} />;
  if (me.isPending) return <StatusScreen message="Oturum kontrol ediliyor…" />;
  if (me.isError)
    return (
      <StatusScreen
        message="Sunucuya ulaşılamadı. Bağlantını kontrol edip tekrar dene."
        action={{
          label: 'Tekrar dene',
          onClick: () => {
            void me.refetch();
          },
        }}
      />
    );
  if (redirect) return <StatusScreen message="Yönlendiriliyor…" />;
  if (route.kind === 'auth') return <AuthPage mode={route.mode} />;
  // Keyed by account: when another tab signs a different one in, nothing of the previous one's terminal survives.
  if (route.kind === 'dashboard' && me.data)
    return (
      <Suspense fallback={<StatusScreen message="Çalışma alanı açılıyor…" />}>
        <TerminalPage key={me.data.id} me={me.data} workspaceId={route.workspaceId} />
      </Suspense>
    );
  return <StatusScreen message="Yönlendiriliyor…" />;
}
