import '@fontsource-variable/geist/wght.css';
import '@fontsource-variable/geist-mono/wght.css';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './app/App';
import { installSessionGuard } from './auth/session';
import { applyTheme } from './ui/theme';
import './styles/tokens.css';
import './styles/global.css';

const queryClient = new QueryClient({
  defaultOptions: { queries: { refetchOnWindowFocus: false } },
});
// A session that ends anywhere (another device, another tab, expiry) signs this tab out instead of leaving it stuck.
installSessionGuard(queryClient);

const root = document.getElementById('root');
if (!root) throw new Error('#root element is missing from index.html');

// Before the first paint, so a light-theme user never sees a dark flash.
applyTheme();

createRoot(root).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>,
);
