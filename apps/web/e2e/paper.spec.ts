import { expect, test, type Page } from '@playwright/test';
import {
  addSymbol,
  chartCanvas,
  firstChart,
  lastPrice,
  placeFromTicket,
  region,
  register,
  setLimitPrice,
  showTab,
  ticket,
} from './helpers';

const FILL_TIMEOUT_MS = 45_000;

async function openThyao(page: Page) {
  await register(page);
  const watchlist = region(page, /^Takip listesi/);
  await addSymbol(watchlist, 'thy', 'THYAO');
  await watchlist.getByRole('row', { name: /^THYAO\b/ }).click();
  await expect(chartCanvas(firstChart(page))).toHaveAttribute('data-bar-count', /^[1-9]\d*$/);
  await expect(ticket(page).getByRole('heading', { name: 'THYAO' })).toBeVisible();
  return watchlist;
}

test('grafikten limit alış taslağı onaylanınca emir açılır, sentetik kotasyonla kısmen sonra tamamen dolar', async ({
  page,
}) => {
  const watchlist = await openThyao(page);
  const canvas = chartCanvas(firstChart(page));
  const box = await canvas.boundingBox();
  if (!box) throw new Error('The chart canvas has no layout box.');
  const orders: string[] = [];
  page.on('request', (request) => {
    if (request.method() === 'POST' && new URL(request.url()).pathname === '/api/paper/orders')
      orders.push(request.url());
  });

  await canvas.click({ button: 'right', position: { x: box.width / 2, y: box.height * 0.1 } });
  await page.getByRole('menuitem', { name: /limit alış taslağı/ }).click();
  const form = ticket(page);
  await expect(
    form.getByText(/Grafikten limit alış taslağı: .* yuvarlandı\. Emir gönderilmedi\./),
  ).toBeVisible();
  await expect(form.getByLabel('Limit fiyat')).not.toHaveValue('');
  expect(orders).toHaveLength(0);

  // A marketable limit a little above the last price, so the synthetic quotes fill it in several pieces.
  await setLimitPrice(form, (await lastPrice(watchlist, 'THYAO')) * 1.03);
  const dialog = await placeFromTicket(page, '1500');
  await expect(dialog).toBeHidden();
  await expect(form.getByRole('status').filter({ hasText: 'Emir alındı' })).toBeVisible();
  expect(orders).toHaveLength(1);

  const history = await showTab(page, 'Emir geçmişi');
  await expect(history.getByRole('row', { name: /^THYAO/ }).filter({ hasText: 'Gerçekleşti' })).toContainText(
    '1.500 / 1.500',
    { timeout: FILL_TIMEOUT_MS },
  );
  const fills = await showTab(page, 'Gerçekleşmeler');
  expect(await fills.getByRole('row', { name: /^THYAO/ }).count()).toBeGreaterThan(1);
  const positions = await showTab(page, 'Pozisyonlar');
  await expect(positions.getByRole('row', { name: /^THYAO/ })).toContainText('1.500');
  const balances = await showTab(page, 'Bakiye');
  await expect(balances.getByRole('row', { name: /^TRY/ })).not.toContainText('₺1.000.000,00');
  const tryBalance = await balances.getByRole('row', { name: /^TRY/ }).textContent();

  await page.reload();
  await expect((await showTab(page, 'Pozisyonlar')).getByRole('row', { name: /^THYAO/ })).toContainText(
    '1.500',
  );
  await expect((await showTab(page, 'Bakiye')).getByRole('row', { name: /^TRY/ })).toHaveText(
    tryBalance ?? '',
  );
  await expect((await showTab(page, 'Emir geçmişi')).getByRole('row', { name: /^THYAO/ })).toContainText(
    'Gerçekleşti',
  );
});

test('yanıt ağda kaybolunca aynı anahtarla yeniden denenir ve tek emir oluşur', async ({ page }) => {
  const watchlist = await openThyao(page);
  const keys: string[] = [];
  let dropped = false;
  await page.route('**/api/paper/orders', async (route) => {
    keys.push(route.request().headers()['idempotency-key'] ?? '');
    if (dropped) return route.continue();
    dropped = true;
    await route.fetch();
    return route.abort('failed');
  });

  // Far below the market, so the order stays open and is easy to count.
  await setLimitPrice(ticket(page), (await lastPrice(watchlist, 'THYAO')) * 0.5);
  const dialog = await placeFromTicket(page, '10');
  await expect(dialog.getByText('Durum belirsiz, kontrol ediliyor', { exact: false })).toBeVisible();
  await expect(dialog).toBeHidden();
  await expect(ticket(page).getByRole('status').filter({ hasText: 'Emir alındı' })).toBeVisible();

  expect(keys.length).toBeGreaterThanOrEqual(2);
  expect(new Set(keys).size).toBe(1);
  const open = await page.request.get('/api/paper/orders?status=open');
  expect(((await open.json()) as unknown[]).length).toBe(1);
  await expect(region(page, /^Açık emirler$/).getByRole('row', { name: /^THYAO/ })).toHaveCount(1);
});

test('A grubuna bağlı emir formunda sembol değişince taslak temizlenir', async ({ page }) => {
  const watchlist = await openThyao(page);
  await addSymbol(watchlist, 'garanti', 'GARAN');
  const form = ticket(page);
  await form.getByLabel('Adet').fill('25');

  await watchlist.getByRole('row', { name: /^GARAN\b/ }).click();

  await expect(form.getByRole('heading', { name: 'GARAN' })).toBeVisible();
  await expect(form.getByText('Sembol değişti, taslak temizlendi.')).toBeVisible();
  await expect(form.getByLabel('Adet')).toHaveValue('');
});
