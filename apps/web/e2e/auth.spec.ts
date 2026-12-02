import { expect, test } from '@playwright/test';
import { DASHBOARD_URL, logout, register, submitCredentials, uniqueUser } from './helpers';

test('ana sayfadan kayıt, çıkış, giriş ve yenilemeden sonra oturumun korunması', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Seansın tamamı, tek ekranda.');
  await page.getByRole('banner').getByRole('link', { name: 'Hesap oluştur' }).click();
  await expect(page).toHaveURL('/register');

  const user = uniqueUser();
  await submitCredentials(page, user, 'Hesap oluştur');
  const signedIn = page.getByText(user.email);
  await expect(page).toHaveURL(DASHBOARD_URL);
  await expect(signedIn).toBeVisible();

  await page.reload();
  await expect(signedIn).toBeVisible();

  await logout(page);
  await expect(page.getByRole('heading', { name: 'Oturum aç' })).toBeVisible();

  await page.reload();
  await expect(page.getByRole('heading', { name: 'Oturum aç' })).toBeVisible();

  await submitCredentials(page, user, 'Giriş yap');
  await expect(signedIn).toBeVisible();
  await expect(page).toHaveURL(DASHBOARD_URL);

  await page.reload();
  await expect(signedIn).toBeVisible();
});

test('oturumsuz panel adresi girişe, girişten sonra istenen çalışma alanına götürür', async ({ page }) => {
  const user = await register(page);
  const workspaceUrl = new URL(page.url()).pathname;
  await logout(page);

  await page.goto(workspaceUrl);
  await expect(page).toHaveURL(`/login?next=${encodeURIComponent(workspaceUrl)}`);
  await submitCredentials(page, user, 'Giriş yap');

  await expect(page).toHaveURL(workspaceUrl);
});

test('hatalı parola genel bir hata mesajı gösterir', async ({ page }) => {
  await page.goto('/login');
  await submitCredentials(page, uniqueUser(), 'Giriş yap');

  await expect(page.getByRole('alert')).toHaveText('E-posta veya parola hatalı.');
});
