import { expect, test } from '@playwright/test';
import {
  addSymbol,
  chartCanvas,
  chooseInterval,
  connectionBadge,
  firstChart,
  region,
  register,
} from './helpers';
import { OwnStack } from './ownStack';

const stack = new OwnStack(
  process.env.E2E_RESTART_API_URL ?? 'https://localhost:5182',
  `http://localhost:${process.env.E2E_RESTART_WEB_PORT ?? '5175'}`,
);
const MINUTE_MS = 60_000;
const BOUNDARY_MARGIN_MS = 2_000;
const RECONNECT_TIMEOUT_MS = 90_000;
const FIRST_REQUEST_TIMEOUT_MS = 30_000;

test.use({ baseURL: stack.webUrl });
test.describe.configure({ timeout: 360_000 });

test.beforeAll(async () => {
  test.setTimeout(300_000);
  OwnStack.build();
  await stack.startApi();
  await stack.startWeb();
});

test.afterAll(() => {
  stack.stop();
});

const drawn = async (canvas: ReturnType<typeof chartCanvas>) => ({
  count: Number(await canvas.getAttribute('data-bar-count')),
  last: Number(await canvas.getAttribute('data-last-bar')),
});

test('API yeniden başlatılınca istemci yeniden bağlanır ve grafik boşluksuz devam eder', async ({ page }) => {
  await register(page, undefined, FIRST_REQUEST_TIMEOUT_MS);
  await expect(connectionBadge(page)).toHaveText(/Bağlı$/);
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'thy', 'THYAO');
  await chooseInterval(firstChart(page), '1m');
  await watchlist.getByRole('row', { name: /^THYAO\b/ }).click();
  const canvas = chartCanvas(firstChart(page));
  await expect(canvas).toHaveAttribute('data-bar-count', /^[1-9]\d*$/);
  const before = await drawn(canvas);

  // Down across a minute boundary, so the bar that opens meanwhile must come back through the resync.
  stack.stopApi();
  await expect(connectionBadge(page)).toHaveText(/Yeniden bağlanıyor$/);
  const nextMinute = Math.ceil(Date.now() / MINUTE_MS) * MINUTE_MS;
  await page.waitForTimeout(nextMinute - Date.now() + BOUNDARY_MARGIN_MS);
  await stack.startApi();

  await expect(connectionBadge(page)).toHaveText(/Bağlı$/, { timeout: RECONNECT_TIMEOUT_MS });
  await expect.poll(async () => (await drawn(canvas)).last).toBeGreaterThan(before.last);
  const after = await drawn(canvas);
  // One bar per minute on the 1m chart: as many new bars as minutes passed means none is missing.
  expect(after.count - before.count).toBe((after.last - before.last) / 60);
  await expect(firstChart(page).getByText('Sentetik')).toBeVisible();
});
