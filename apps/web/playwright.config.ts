import { defineConfig, devices } from '@playwright/test';

// Defaults match the documented dev stack; E2E_API_URL / E2E_WEB_PORT let a second stack run beside a dev
// session that already holds 5081 and 5173.
const apiUrl = process.env.E2E_API_URL ?? 'https://localhost:5081';
const workerUrl = process.env.E2E_WORKER_URL ?? 'http://localhost:5190';
const webPort = process.env.E2E_WEB_PORT ?? '5173';
const webUrl = `http://localhost:${webPort}`;
const startupTimeoutMs = 180_000;

// Runs against the local dev stack: the API reads the git-ignored repository .env (Development only).
export default defineConfig({
  testDir: './e2e',
  forbidOnly: Boolean(process.env.CI),
  retries: 0,
  workers: 1,
  timeout: 60_000,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: webUrl,
    trace: 'retain-on-failure',
  },
  projects: [
    { name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
  ],
  webServer: [
    {
      // The synthetic market (AlwaysOpen in Development): trades, bars and quotes for the live tests.
      command: `dotnet run --project ../../src/Terminal.MarketWorker -- --urls ${workerUrl}`,
      url: `${workerUrl}/health/ready`,
      reuseExistingServer: !process.env.CI,
      timeout: startupTimeoutMs,
    },
    {
      command: `dotnet run --project ../../src/Terminal.Api --launch-profile https -- --urls ${apiUrl}`,
      url: `${apiUrl}/health/ready`,
      // Every browser test signs in from 127.0.0.1; the per-IP limit itself is covered by integration tests.
      env: { RateLimiting__Auth__PermitsPerMinute: '1000' },
      ignoreHTTPSErrors: true,
      reuseExistingServer: !process.env.CI,
      timeout: startupTimeoutMs,
    },
    {
      command: `pnpm exec vite --port ${webPort} --strictPort`,
      url: webUrl,
      env: { TERMINAL_API_URL: apiUrl },
      reuseExistingServer: !process.env.CI,
      timeout: startupTimeoutMs,
    },
  ],
});
