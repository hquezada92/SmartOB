import { expect, test } from '@playwright/test';

const DEV_PASSWORD = process.env.E2E_PASSWORD || 'SmartOB!Dev123';

test.describe('SmartOB Auth, RBAC, i18n & Dark Mode', () => {
  test('technician sees domain navigation but not admin links, and can toggle ES and dark mode', async ({ page }) => {
    await page.goto('/login');
    await page.fill('#email', 'tech@demo.smartob.local');
    await page.fill('#password', DEV_PASSWORD);
    await page.click('[data-testid="login-submit"]');

    await expect(page).toHaveURL(/\/$/);
    await expect(page.getByText('Orders')).toBeVisible();
    await expect(page.getByText('Audit Logs')).not.toBeVisible();

    await page.click('[data-testid="toggle-lang"]');
    await expect(page.getByText('Órdenes')).toBeVisible();

    await page.click('[data-testid="toggle-theme"]');
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  });
});
