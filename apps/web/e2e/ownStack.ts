import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import path from 'node:path';
import { request } from '@playwright/test';

const repoRoot = path.resolve(import.meta.dirname, '../../..');
const webRoot = path.resolve(import.meta.dirname, '..');
const apiBuild = path.join(webRoot, 'test-results', 'own-api');
const READY_TIMEOUT_MS = 120_000;
const POLL_MS = 500;

/**
 * A private API and Vite pair for tests that must stop and restart the API. Their ports stay clear of the shared
 * stack (5081/5173) and of the side stack (5181/5174), and the API runs from its own build output so nothing the
 * developer is running gets locked or touched.
 */
export class OwnStack {
  private api: ChildProcess | null = null;
  private web: ChildProcess | null = null;

  constructor(
    readonly apiUrl: string,
    readonly webUrl: string,
  ) {}

  static build(): void {
    const result = spawnSync(
      'dotnet',
      [
        'build',
        path.join(repoRoot, 'src', 'Terminal.Api'),
        '-c',
        'Release',
        '-o',
        apiBuild,
        '-nologo',
        '-v',
        'q',
      ],
      { stdio: 'inherit' },
    );
    if (result.status !== 0) throw new Error(`API build failed with exit code ${String(result.status)}`);
  }

  async startApi(): Promise<void> {
    this.api = spawn('dotnet', [path.join(apiBuild, 'Terminal.Api.dll'), '--urls', this.apiUrl], {
      cwd: repoRoot,
      env: {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: 'Development',
        RateLimiting__Auth__PermitsPerMinute: '1000',
      },
      stdio: 'ignore',
    });
    await waitFor(`${this.apiUrl}/health/ready`);
  }

  stopApi(): void {
    stopTree(this.api);
    this.api = null;
  }

  async startWeb(): Promise<void> {
    const port = new URL(this.webUrl).port;
    this.web = spawn('pnpm', ['exec', 'vite', '--port', port, '--strictPort'], {
      cwd: webRoot,
      env: { ...process.env, TERMINAL_API_URL: this.apiUrl },
      stdio: 'ignore',
      shell: process.platform === 'win32',
    });
    await waitFor(this.webUrl);
  }

  stop(): void {
    stopTree(this.web);
    this.stopApi();
  }
}

function stopTree(child: ChildProcess | null): void {
  if (child?.pid === undefined || child.exitCode !== null) return;
  if (process.platform === 'win32')
    spawnSync('taskkill', ['/pid', String(child.pid), '/T', '/F'], { stdio: 'ignore' });
  else child.kill('SIGKILL');
}

async function waitFor(url: string): Promise<void> {
  const client = await request.newContext({ ignoreHTTPSErrors: true });
  const deadline = Date.now() + READY_TIMEOUT_MS;
  try {
    while (Date.now() < deadline) {
      const ok = await client.get(url, { failOnStatusCode: false, timeout: 2_000 }).then(
        (response) => response.ok(),
        () => false,
      );
      if (ok) return;
      await new Promise((resolve) => setTimeout(resolve, POLL_MS));
    }
    throw new Error(`${url} did not become ready in time`);
  } finally {
    await client.dispose();
  }
}
