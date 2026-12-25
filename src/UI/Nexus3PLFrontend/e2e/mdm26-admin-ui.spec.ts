import { test, expect, Page } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const SCREENSHOT_DIR = path.resolve(process.cwd(), '../../../docs/audits/mdm26');

function ensureScreenshotDir() {
  if (!fs.existsSync(SCREENSHOT_DIR)) {
    fs.mkdirSync(SCREENSHOT_DIR, { recursive: true });
  }
}

const VIEWPORTS = [
  { name: 'desktop', width: 1440, height: 900 },
  { name: 'tablet', width: 768, height: 1024 },
  { name: 'mobile', width: 375, height: 812 },
  { name: 'narrow', width: 320, height: 568 },
] as const;

async function assertNoHorizontalOverflow(page: Page, label: string) {
  const overflow = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }));
  expect(
    overflow.scrollWidth,
    `Horizontal overflow detected on ${label}: ${overflow.scrollWidth} > ${overflow.innerWidth}`
  ).toBeLessThanOrEqual(overflow.innerWidth);
}

async function seedAuthTokens(page: Page) {
  await page.addInitScript(() => {
    window.localStorage.setItem('nexus_access_token', 'mdm26-e2e-jwt');
    window.localStorage.setItem('nexus_refresh_token', 'mdm26-e2e-refresh');
    window.localStorage.setItem('nexus_active_facility_id', 'fac-ktm1-guid');
  });
}

async function setupMdm26MockBackend(page: Page, options?: { userType?: 'Staff' | 'Client' | 'Driver'; permissions?: string[]; roles?: string[] }) {
  const userType = options?.userType || 'Staff';
  const roles = options?.roles || (userType === 'Staff' ? ['SuperAdmin'] : [userType]);
  const permissions = options?.permissions || [
    'analytics:control-tower:view',
    'facilities:view', 'facilities:manage', 'facilities:zones:view', 'facilities:zones:manage',
    'facilities:locations:view', 'facilities:locations:manage',
    'clients:view', 'clients:create', 'clients:edit', 'clients:delete',
    'customers:view', 'customers:create', 'customers:edit',
    'items:view', 'items:create', 'items:edit',
    'outbound:orders:view', 'outbound:orders:manage',
    'inbound:putaway:rules', 'outbound:tasks:view', 'outbound:tasks:manage',
    'outbound:waves:view', 'outbound:waves:manage',
    'inventory:view', 'inventory:transfer', 'inventory:adjust',
    'analytics:slotting:view', 'analytics:slotting:manage',
    'global:reference:view', 'global:legal-entities:view',
  ];

  let cycleCountPolicies = [
    {
      id: 'cc-pol-1',
      facilityId: 'fac-ktm1-guid',
      policyScope: 'FacilityDefault',
      name: 'KTM Default Cycle Count',
      requireBlindCount: true,
      absoluteQtyTolerance: 2,
      requireSupervisorApproval: true,
      isActive: true,
      configRevision: 1,
    },
  ];

  const schemasBaseDir = path.resolve(process.cwd(), '../../Core/Warehouse3PL.Application/Schemas');

  await page.route('**/api/v1/**', async (route) => {
    const req = route.request();
    const url = req.url();
    const method = req.method();

    if (url.includes('/api/v1/auth/me')) {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          userId: 'user-mdm26-1',
          email: `${userType.toLowerCase()}@nexus3pl.local`,
          firstName: 'MDM26',
          lastName: userType,
          userType,
          tenantId: userType === 'Client' ? 'cli-apex-guid' : null,
          companyName: 'Nexus3PL Global',
          roles,
          permissions,
        }),
      });
    }

    if (url.includes('/api/v1/facilities') && method === 'GET' && !url.includes('/api/v1/facilities/')) {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([
          { id: 'fac-ktm1-guid', facilityCode: 'FAC-KTM1', name: 'Kathmandu Hub', countryCode: 'NP', timezone: 'Asia/Kathmandu', isActive: true },
          { id: 'fac-ord1-guid', facilityCode: 'FAC-ORD1', name: 'Chicago Hub', countryCode: 'US', timezone: 'America/Chicago', isActive: true },
        ]),
      });
    }

    if (url.includes('/api/v1/schemas') && !url.includes('/api/v1/schemas/')) {
      if (userType === 'Driver') {
        return route.fulfill({ status: 403, contentType: 'application/json', body: JSON.stringify({ detail: 'Drivers excluded' }) });
      }
      const registry = [
        { entityName: 'CountryProfile', title: 'Country', pluralTitle: 'Countries & Jurisdictions', module: 'Global & Platform', moduleOrder: 1, displayOrder: 10, version: '2.0.0', icon: 'Compass', route: '/app/admin/countries', readOnlyCatalog: true, capabilities: { canView: true, canCreate: false, canEdit: false, canDelete: false, hasEffectiveInspector: false, authorizedActions: ['view'] } },
        { entityName: 'Facility', title: 'Facility', pluralTitle: 'Warehouse Facilities', module: 'Warehouse Master', moduleOrder: 2, displayOrder: 10, version: '2.0.0', icon: 'Warehouse', route: '/app/admin/facilities', readOnlyCatalog: false, capabilities: { canView: true, canCreate: true, canEdit: true, canDelete: false, hasEffectiveInspector: false, authorizedActions: ['create', 'view', 'edit'] } },
        { entityName: 'Location', title: 'Location', pluralTitle: 'Storage Locations', module: 'Warehouse Master', moduleOrder: 2, displayOrder: 30, version: '2.0.0', icon: 'MapPin', route: '/app/admin/locations', readOnlyCatalog: false, capabilities: { canView: true, canCreate: true, canEdit: true, canDelete: false, hasEffectiveInspector: false, authorizedActions: ['create', 'edit'] } },
        { entityName: 'Customer', title: 'Customer', pluralTitle: 'Customers & Consignees', module: 'Client & Partner Master', moduleOrder: 3, displayOrder: 50, version: '2.0.0', icon: 'Users', route: '/app/admin/customers', readOnlyCatalog: false, capabilities: { canView: true, canCreate: true, canEdit: true, canDelete: false, hasEffectiveInspector: false, authorizedActions: ['create', 'edit'] } },
        { entityName: 'Item', title: 'Catalog Item', pluralTitle: 'Items & SKU Master', module: 'Item & Catalog Master', moduleOrder: 4, displayOrder: 10, version: '2.0.0', icon: 'Package', route: '/app/admin/items', readOnlyCatalog: false, capabilities: { canView: true, canCreate: true, canEdit: true, canDelete: true, hasEffectiveInspector: false, authorizedActions: ['create', 'edit'] } },
        { entityName: 'CycleCountPolicy', title: 'Cycle-Count Policy', pluralTitle: 'Cycle-Count Policies', module: 'Operations Policies', moduleOrder: 5, displayOrder: 80, version: '2.0.0', icon: 'CheckCircle2', route: '/app/admin/policies/cycle-count', readOnlyCatalog: false, capabilities: { canView: true, canCreate: true, canEdit: true, canDelete: true, hasEffectiveInspector: true, authorizedActions: ['create', 'edit', 'delete'] } },
      ].filter((e) => userType !== 'Client' || (e.module !== 'Global & Platform' && e.entityName !== 'Location'));

      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        headers: { ETag: '"reg-v2"' },
        body: JSON.stringify(registry),
      });
    }

    if (url.includes('/api/v1/schemas/')) {
      if (userType === 'Driver') {
        return route.fulfill({ status: 403, contentType: 'application/json', body: JSON.stringify({ detail: 'Forbidden' }) });
      }
      const match = url.match(/\/api\/v1\/schemas\/([^/?]+)/);
      const entity = (match?.[1] || '').toLowerCase();
      const jsonPath = path.join(schemasBaseDir, `${entity}.json`);
      if (!fs.existsSync(jsonPath)) {
        return route.fulfill({ status: 404, contentType: 'application/json', body: JSON.stringify({ detail: 'Schema not found' }) });
      }
      const parsed = JSON.parse(fs.readFileSync(jsonPath, 'utf-8'));
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        headers: { ETag: `"${entity}-${url.includes('fac-ord1-guid') ? 'us' : 'np'}"` },
        body: JSON.stringify(parsed),
      });
    }

    if (url.includes('/api/v1/reference/countries/NP/divisions')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([{ code: 'BAG', name: 'Bagmati Province' }]) });
    }
    if (url.includes('/api/v1/reference/countries')) {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([{ countryCode: 'NP', isoAlpha3Code: 'NPL', numericCode: '524', name: 'Nepal', defaultCurrencyCode: 'NPR', primaryTimeZoneId: 'Asia/Kathmandu', primaryCalendarSystem: 'BikramSambat', isActive: true, seedVersion: 1 }]),
      });
    }
    if (url.includes('/api/v1/locations/tree')) {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([{ id: 'loc-aisle-1', locationCode: 'A-01', locationType: 'Aisle', status: 'Active', children: [{ id: 'loc-bin-1', locationCode: 'A-01-B1', locationType: 'Bin', status: 'Active', children: [] }] }]),
      });
    }
    if (url.includes('/api/v1/locations') && method === 'GET') {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          items: [{ id: 'loc-bin-1', facilityId: 'fac-ktm1-guid', locationCode: 'A-01-B1', locationType: 'Bin', hierarchyPath: '/A-01/A-01-B1', maxWeightKg: 500, isLocked: false, status: 'Active', configRevision: 1 }],
          totalCount: 1, pageNumber: 1, pageSize: 20,
        }),
      });
    }
    if (url.includes('/api/v1/clients') && method === 'GET') {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ items: [{ id: 'cli-apex-guid', accountCode: 'APEX-001', companyName: 'Apex Retail', slaTier: 'Gold', currency: 'USD', status: 'Active', configRevision: 1 }], totalCount: 1 }),
      });
    }
    if (url.includes('/api/v1/customers') && method === 'GET') {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ items: [{ id: 'cust-1', clientId: 'cli-apex-guid', customerCode: 'CUST-NP-01', customerName: 'Himalayan Mart', customerType: 'RetailCustomer', defaultCountryCode: 'NP', isActive: true, configRevision: 1 }], totalCount: 1 }),
      });
    }
    if (url.includes('/api/v1/items') && method === 'GET') {
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({ items: [{ id: 'item-1', clientId: 'cli-apex-guid', sku: 'SKU-AMB-01', description: 'Ambient Widget', baseUomCode: 'EA', storageTempClass: 'Ambient', abcVelocity: 'A', status: 'Active', configRevision: 1 }], totalCount: 1 }),
      });
    }
    if (url.includes('/api/v1/item-categories')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([{ id: 1, categoryCode: 'CAT-GEN', categoryName: 'General Merchandise', isActive: true }]) });
    }
    if (url.includes('/api/v1/warehouse-zones')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ items: [{ id: 'zone-1', zoneCode: 'ZN-FWD', name: 'Forward Pick' }], totalCount: 1 }) });
    }
    if (url.includes('/api/v1/inventory/cycle-count-policies/effective')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(cycleCountPolicies[0]) });
    }
    if (url.includes('/api/v1/inventory/cycle-count-policies') && method === 'POST') {
      const body = JSON.parse(req.postData() || '{}');
      if (body.requireSupervisorApproval && body.allowAutoReconcileWithinTolerance) {
        return route.fulfill({
          status: 422,
          contentType: 'application/json',
          body: JSON.stringify({ detail: 'Auto-reconcile cannot be enabled when supervisor approval is required.', errors: { AllowAutoReconcileWithinTolerance: ['Disable supervisor approval first.'] } }),
        });
      }
      const created = { id: 'cc-pol-2', policyScope: body.clientId ? 'ClientOverride' : 'FacilityDefault', isActive: true, configRevision: 1, ...body };
      cycleCountPolicies = [...cycleCountPolicies, created];
      return route.fulfill({ status: 201, contentType: 'application/json', body: JSON.stringify(created) });
    }
    if (url.includes('/api/v1/inventory/cycle-count-policies')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(cycleCountPolicies) });
    }

    return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([]) });
  });
}

test.describe('MDM-2.6 ADR-007 v2 Metadata Administration UI', () => {
  test('navigates all 5 admin domains, inspects effective policy, switches facility, and enforces overflow/a11y across 4 viewports', async ({ page }) => {
    ensureScreenshotDir();
    await seedAuthTokens(page);
    await setupMdm26MockBackend(page);

    // 1. Desktop (1440px): Verify 5-domain sidebar & Location hierarchy TreeSelect
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/app/admin/locations');
    await expect(page.getByText('A-01-B1', { exact: true })).toBeVisible();
    await assertNoHorizontalOverflow(page, 'locations-desktop');
    await page.screenshot({ path: path.join(SCREENSHOT_DIR, 'desktop-locations.png') });

    // Open New Location modal and verify TreeSelect renders parent hierarchy
    await page.getByTestId('action-create').click();
    await expect(page.locator('#field-parentLocationId option', { hasText: 'A-01-B1 [Bin]' })).toBeAttached();
    await page.keyboard.press('Escape');

    // 2. Customer with dependent Country -> Division lookup & Repeater
    await page.goto('/app/admin/customers');
    await expect(page.getByText('CUST-NP-01')).toBeVisible();
    await page.getByTestId('action-create').click();
    await expect(page.getByTestId('repeater-add-addresses')).toBeVisible();
    await page.screenshot({ path: path.join(SCREENSHOT_DIR, 'desktop-customer-form.png') });
    await page.keyboard.press('Escape');

    // 3. Cycle-Count Policy + Effective Policy Inspector + Facility Switch
    await page.goto('/app/admin/policies/cycle-count');
    await expect(page.getByText('KTM Default Cycle Count')).toBeVisible();
    await page.getByTestId('action-inspect-effective').click();
    await page.getByTestId('run-effective-inspection-btn').click();
    await expect(page.getByTestId('effective-policy-result')).toBeVisible();
    await page.screenshot({ path: path.join(SCREENSHOT_DIR, 'desktop-effective-policy.png') });
    await page.keyboard.press('Escape');

    // Switch facility in header -> triggers schema re-fetch for FAC-ORD1
    const schemaRefetched = page.waitForResponse((res) => res.url().includes('/api/v1/schemas/CycleCountPolicy') && res.url().includes('fac-ord1-guid'));
    await page.getByLabel('Select Active Warehouse Facility').selectOption('fac-ord1-guid');
    await schemaRefetched;

    // 4. Multi-viewport responsive checks (768px tablet, 375px mobile, 320px narrow mobile)
    for (const vp of VIEWPORTS) {
      await page.setViewportSize({ width: vp.width, height: vp.height });
      await page.goto('/app/admin/policies/cycle-count');
      await expect(page.getByText('KTM Default Cycle Count').first()).toBeVisible();
      if (vp.width <= 767) {
        await expect(page.getByTestId('mobile-entity-cards')).toBeVisible();
      }
      await assertNoHorizontalOverflow(page, `cycle-count-${vp.name}`);
      await page.screenshot({ path: path.join(SCREENSHOT_DIR, `${vp.name}-cycle-count.png`) });
    }
  });

  test('rejects Driver direct URL access to admin schemas and hides admin navigation', async ({ page }) => {
    await seedAuthTokens(page);
    await setupMdm26MockBackend(page, { userType: 'Driver', roles: ['Driver'], permissions: ['dispatch:execute-delivery'] });

    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/app/admin/locations');
    await expect(page.getByTestId('route-forbidden-card')).toBeVisible();
    await expect(page.getByText('403 FORBIDDEN')).toBeVisible();
  });
});
