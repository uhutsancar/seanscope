import { expect, test } from '@playwright/test';
import { chooseInterval, firstChart, nextSave, register, secondChart } from './helpers';

const checked = (chart: ReturnType<typeof firstChart>) =>
  chart.getByRole('group', { name: 'Periyot' }).locator('input:checked');

test('eski sekmeden yapılan kayıt çakışma uyarısı gösterir ve yeni düzeni ezmez', async ({ context }) => {
  const stale = await context.newPage();
  await register(stale);
  const fresh = await context.newPage();
  await fresh.goto(stale.url());
  await expect(secondChart(fresh)).toBeVisible();

  const freshSave = nextSave(fresh);
  await chooseInterval(secondChart(fresh), '5m');
  expect((await freshSave).status()).toBe(200);

  const staleSave = nextSave(stale);
  await chooseInterval(firstChart(stale), '1h');
  expect((await staleSave).status()).toBe(409);
  const banner = stale.getByRole('alert').filter({ hasText: 'başka bir sekmede değişti' });
  await expect(banner).toBeVisible();
  await expect(stale.locator('[data-status]')).toHaveAttribute('data-status', 'conflict');

  await fresh.reload();
  await expect(checked(secondChart(fresh))).toHaveValue('5m');
  await expect(checked(firstChart(fresh))).toHaveValue('15m');

  await banner.getByRole('button', { name: 'Sunucudakini yükle' }).click();
  await expect(banner).toHaveCount(0);
  await expect(checked(secondChart(stale))).toHaveValue('5m');
  await expect(checked(firstChart(stale))).toHaveValue('15m');
});

test('"Benimkiyle üzerine yaz" yeni sürümle tekrar kaydeder', async ({ context }) => {
  const stale = await context.newPage();
  await register(stale);
  const fresh = await context.newPage();
  await fresh.goto(stale.url());
  await expect(secondChart(fresh)).toBeVisible();
  const freshSave = nextSave(fresh);
  await chooseInterval(secondChart(fresh), '5m');
  await freshSave;

  await chooseInterval(firstChart(stale), '1h');
  const banner = stale.getByRole('alert').filter({ hasText: 'başka bir sekmede değişti' });
  await expect(banner).toBeVisible();
  const overwrite = nextSave(stale);
  await banner.getByRole('button', { name: 'Benimkiyle üzerine yaz' }).click();
  expect((await overwrite).status()).toBe(200);

  await fresh.reload();
  await expect(checked(firstChart(fresh))).toHaveValue('1h');
  await expect(checked(secondChart(fresh))).toHaveValue('1d');
});
