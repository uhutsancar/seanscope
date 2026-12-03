import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The API serves HTTPS with the ASP.NET Core development certificate (cookies are always Secure).
const apiTarget = process.env.TERMINAL_API_URL ?? 'https://localhost:5081';
// An API started with Api__Roles=live serves the hubs; without this setting they go to the same API.
const hubsTarget = process.env.VITE_HUBS_TARGET ?? apiTarget;

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, secure: false },
      '/hubs': { target: hubsTarget, secure: false, ws: true },
    },
  },
  // The terminal's big libraries get chunks of their own, cached apart from app code that changes more often.
  build: {
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            { name: 'charts', test: /node_modules[\\/]lightweight-charts/ },
            { name: 'dock', test: /node_modules[\\/]dockview/ },
            { name: 'signalr', test: /node_modules[\\/](@microsoft[\\/]signalr|@msgpack)/ },
          ],
        },
      },
    },
  },
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.{ts,tsx}'],
    setupFiles: ['./src/test/setup.ts'],
  },
});
