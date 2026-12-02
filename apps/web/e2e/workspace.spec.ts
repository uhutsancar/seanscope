import { expect, test, type Locator, type Page } from '@playwright/test';
import {
  addSymbol,
  chooseInterval,
  DASHBOARD_URL,
  firstChart,
  groupOf,
  logout,
  nextSave,
  region,
  register,
  secondChart,
  submitCredentials,
} from './helpers';

const QUIET_AFTER_SAVE_MS = 1500;

const checkedInterval = (chart: Locator) =>
  chart.getByRole('group', { name: 'Periyot' }).locator('input:checked');

/** Records every request the page makes from now on, as "METHOD /path". */
function recordRequests(page: Page): string[] {
  const seen: string[] = [];
  page.on('request', (request) => {
    seen.push(`${request.method()} ${new URL(request.url()).pathname}`);
  });
  return seen;
}

async function expectOnlyOneSave(page: Page, seen: string[], gesture: () => Promise<void>) {
  seen.length = 0;
  const saved = nextSave(page);
  await gesture();
  expect((await saved).status()).toBe(200);
  await page.waitForTimeout(QUIET_AFTER_SAVE_MS);
  expect(seen.filter((entry) => !entry.startsWith('PUT /api/workspaces/'))).toEqual([]);
  expect(seen.filter((entry) => entry.startsWith('PUT /api/workspaces/'))).toHaveLength(1);
}

/** The detail panel was dropped on the chart's right edge: it now sits in its own group on the chart's row. */
async function expectBesideChart(page: Page) {
  const chart = await groupOf(page, /^Grafik(:.*)?$/).boundingBox();
  const detail = await groupOf(page, /^Varlık detayı/).boundingBox();
  if (!chart || !detail) throw new Error('chart or detail group is missing');
  expect(detail.x).toBeGreaterThanOrEqual(chart.x + chart.width - 2);
  expect(Math.abs(detail.y - chart.y)).toBeLessThan(4);
}

test('takip listesi, bağlantı grubu, periyotlar ve kalıcı yerleşim', async ({ page }) => {
  // 1. Kayıt ve giriş
  const user = await register(page);
  await logout(page);
  await submitCredentials(page, user, 'Giriş yap');
  await expect(page).toHaveURL(DASHBOARD_URL);

  // 2. THYAO ve AAPL aynı listeye
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'thy', 'THYAO');
  await addSymbol(watchlist, 'apple', 'AAPL');

  // 3. İki grafik: biri 5m, diğeri 1d
  await chooseInterval(firstChart(page), '5m');
  await chooseInterval(secondChart(page), '1d');

  // 4. İkisi de A grubunda; listeden AAPL seçilince ikisi de AAPL, periyotlar korunur
  await firstChart(page).getByLabel('Bağlantı grubu').selectOption('A');
  await secondChart(page).getByLabel('Bağlantı grubu').selectOption('A');
  await watchlist.getByRole('row', { name: /^AAPL\b/ }).click();
  await expect(firstChart(page).getByRole('heading', { name: 'AAPL' })).toBeVisible();
  await expect(secondChart(page).getByRole('heading', { name: 'AAPL' })).toBeVisible();
  await expect(checkedInterval(firstChart(page))).toHaveValue('5m');
  await expect(checkedInterval(secondChart(page))).toHaveValue('1d');
  await expect(page.locator('[data-status]')).toHaveAttribute('data-status', 'idle');

  // 5. Sürükle ve boyutlandır: yalnızca tek bir PUT /api/workspaces gider
  const seen = recordRequests(page);
  const detailTab = page.getByRole('tab', { name: 'Varlık detayı' });
  const chartContent = groupOf(page, /^Grafik(:.*)?$/).locator('.dv-content-container');
  const content = await chartContent.boundingBox();
  if (!content) throw new Error('chart group has no box');
  await expectOnlyOneSave(page, seen, () =>
    detailTab.dragTo(chartContent, { targetPosition: { x: content.width * 0.95, y: content.height / 2 } }),
  );
  await expectBesideChart(page);

  const watchGroup = groupOf(page, /^Takip listesi/);
  const before = await watchGroup.boundingBox();
  if (!before) throw new Error('watchlist group has no box');
  await expectOnlyOneSave(page, seen, async () => {
    const x = before.x + before.width + 3;
    const y = before.y + before.height / 2;
    await page.mouse.move(x, y);
    await page.mouse.down();
    await page.mouse.move(x + 90, y, { steps: 12 });
    await page.mouse.up();
  });
  const resized = await watchGroup.boundingBox();
  expect(resized?.width ?? 0).toBeGreaterThan(before.width + 60);

  await page.reload();
  await expect(firstChart(page).getByRole('heading', { name: 'AAPL' })).toBeVisible();
  await expectBesideChart(page);
  await expect(firstChart(page).getByLabel('Bağlantı grubu')).toHaveValue('A');
  await expect(secondChart(page).getByLabel('Bağlantı grubu')).toHaveValue('A');
  await expect(checkedInterval(firstChart(page))).toHaveValue('5m');
  await expect(checkedInterval(secondChart(page))).toHaveValue('1d');
  const restored = await groupOf(page, /^Takip listesi/).boundingBox();
  expect(Math.abs((restored?.width ?? 0) - (resized?.width ?? 0))).toBeLessThan(4);
  await expect(watchlist.getByRole('row', { name: /^THYAO\b/ })).toBeVisible();
});

test('listede klavyeyle gezinme, Enter ile gruba gönderme ve Delete ile çıkarma', async ({ page }) => {
  await register(page);
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'garanti', 'GARAN');
  await addSymbol(watchlist, 'msft', 'MSFT');

  const grid = watchlist.getByRole('grid');
  await grid.focus();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await expect(firstChart(page).getByRole('heading', { name: 'MSFT' })).toBeVisible();

  await page.keyboard.press('Delete');
  await expect(watchlist.getByRole('row', { name: /^MSFT\b/ })).toHaveCount(0);
  await expect(watchlist.getByRole('row', { name: /^GARAN\b/ })).toBeVisible();
});
