import { expect, type Page } from '@playwright/test';

/**
 * Reusable semantic Playwright helpers for the Phase 7.7.7 Concept D application shell.
 * Replaces legacy native `<select>` facility switching and handles collapsible nav groups.
 */

export async function expandNavGroup(page: Page, groupTitle: string): Promise<void> {
  const btn = page.locator('.n3-nav-group-btn', { hasText: groupTitle }).first();
  if ((await btn.count()) === 0) return;
  const expanded = await btn.getAttribute('aria-expanded');
  if (expanded === 'false') {
    await btn.click();
  }
}

export async function navigateViaSidebar(page: Page, href: string, groupTitle?: string): Promise<void> {
  if (groupTitle) {
    await expandNavGroup(page, groupTitle);
  }
  const link = page.locator(`aside a[href="${href}"]`).first();
  if (!(await link.isVisible())) {
    const search = page.getByTestId('sidebar-nav-search');
    if (await search.isVisible()) {
      await search.fill(href);
    }
  }
  await expect(link).toBeVisible({ timeout: 15000 });
  await link.click();
  await page.waitForURL(`**${href}**`, { timeout: 15000 });
  const search = page.getByTestId('sidebar-nav-search');
  if ((await search.count()) > 0 && (await search.inputValue()) === href) {
    await search.fill('');
  }
}

export async function openFacilitySelector(page: Page) {
  const trigger = page.locator('#header-facility-selector');
  await expect(trigger).toBeVisible({ timeout: 15000 });
  await trigger.click();
  const list = page.locator('#header-facility-selector-list');
  await expect(list).toBeVisible({ timeout: 10000 });
  return { trigger, list };
}

export async function selectFacilityByQuery(page: Page, queryOrCode: string): Promise<string> {
  const { trigger, list } = await openFacilitySelector(page);
  const search = page.getByLabel(/Filter Active Warehouse Facility/i);
  if (await search.isVisible()) {
    await search.fill(queryOrCode);
  }
  const option = list.locator('[role="option"]', { hasText: queryOrCode }).first();
  await expect(option).toBeVisible({ timeout: 10000 });
  const text = (await option.textContent())?.trim() || queryOrCode;
  await option.click();
  await expect(trigger).toContainText(queryOrCode, { timeout: 10000 });
  return text;
}
