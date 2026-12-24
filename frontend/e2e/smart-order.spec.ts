import { expect, test } from '@playwright/test';

const DEV_PASSWORD = process.env.E2E_PASSWORD || 'SmartOB!Dev123';

test.describe('SmartOB End-to-End Order Workflow', () => {
  test('technician creates order, runs AI lookup with store links, and submits for approval', async ({ page }) => {
    await page.goto('/login');
    await page.fill('#email', 'tech@demo.smartob.local');
    await page.fill('#password', DEV_PASSWORD);
    await page.click('[data-testid="login-submit"]');

    await page.goto('/orders');
    await page.click('[data-testid="new-order-btn"]');
    await page.fill('#orderTitle', 'E2E Mobile Job Site Order');
    await page.click('[data-testid="create-order-submit"]');

    await expect(page).toHaveURL(/\/orders\/.+/);
    await page.fill('#itemName', '1/2 PVC Ball Valve');
    await page.fill('#itemQty', '2');
    await page.click('[data-testid="add-item-submit"]');

    await page.click('[data-testid="ai-lookup-btn"]');
    await expect(page.locator('[data-testid="store-direct-link"]').first()).toBeVisible();
    await expect(page.locator('[data-testid="order-total"]')).not.toHaveText('$0.00');

    await page.click('[data-testid="submit-order-btn"]');
    await expect(page.locator('[data-testid="order-status"]')).toHaveText('Submitted');
  });
});
