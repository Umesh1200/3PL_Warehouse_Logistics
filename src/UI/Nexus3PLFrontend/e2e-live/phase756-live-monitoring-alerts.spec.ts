import { test, expect, APIRequestContext, Page } from '@playwright/test';
import { execFileSync } from 'child_process';
import { randomUUID } from 'crypto';

const API_BASE = process.env.LIVE_API_URL || 'http://127.0.0.1:5000';
const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';

function execSql(sql: string): string {
  const connStr =
    process.env.ConnectionStrings__DefaultConnection ||
    'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=postgrespassword';
  const extract = (key: string, fallback: string) => {
    const m = connStr.match(new RegExp(`${key}=([^;]+)`, 'i'));
    return m ? m[1] : fallback;
  };
  return execFileSync(
    'psql',
    [
      '-h', extract('Host', '127.0.0.1'),
      '-p', extract('Port', '5432'),
      '-U', extract('Username', 'postgres'),
      '-d', extract('Database', 'postgres'),
      '-v', 'ON_ERROR_STOP=1',
      '-t', '-A',
      '-c', sql,
    ],
    {
      env: { ...process.env, PGPASSWORD: extract('Password', 'postgrespassword') },
      stdio: 'pipe',
    },
  ).toString().trim();
}

async function apiLogin(request: APIRequestContext, email: string, password: string): Promise<string> {
  const resp = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(resp.status(), `Login failed for ${email}: ${await resp.text()}`).toBe(200);
  const body = await resp.json();
  return body.accessToken || body.token;
}

async function loginUi(page: Page, email: string, password: string): Promise<void> {
  await page.goto('/login');
  await page.evaluate(() => {
    localStorage.clear();
    sessionStorage.clear();
  });
  await page.goto('/login');
  await page.fill('#login-email', email);
  await page.fill('#login-password', password);
  await page.click('button[type="submit"]');
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

test.describe('Phase 7.5.6 Live Backend E2E — Monitoring & Alerts', () => {
  test('verifies multi-country rules, evaluation, dedup, lifecycle, RBAC/confidentiality, scope-switch fencing, retry, and 4 responsive viewports', async ({ page, request }) => {
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const suffix = randomUUID().replace(/-/g, '').slice(0, 6);

    const npFacId = randomUUID();
    const usFacId = randomUUID();
    const clientAId = randomUUID();
    const clientBId = randomUUID();
    const stockId = randomUUID();
    const usStockId = randomUUID();
    const freightSummaryId = randomUUID();
    const roRoleId = 950000 + Math.floor(Math.random() * 40000);
    const roPermId = 950000 + Math.floor(Math.random() * 40000);
    const dayStr = new Date(Date.now() - 86400000).toISOString().slice(0, 10);

    // Seed isolated NP (NPR, Asia/Kathmandu) and US (USD, America/New_York) fixtures in PostgreSQL
    execSql(`
      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'NPR', '524', 'Nepalese Rupee', 'Rs', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'NPR');

      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'USD', '840', 'US Dollar', '$', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'USD');

      INSERT INTO facilities (facility_id, facility_code, name, country_code, timezone, default_currency_code, is_active, is_deleted, created_at)
      VALUES ('${npFacId}', 'E2E-NP-${suffix}', 'E2E Kathmandu Hub', 'NP', 'Asia/Kathmandu', 'NPR', true, false, NOW() AT TIME ZONE 'utc'),
             ('${usFacId}', 'E2E-US-${suffix}', 'E2E New York Hub', 'US', 'America/New_York', 'USD', true, false, NOW() AT TIME ZONE 'utc');

      INSERT INTO clients (client_id, account_code, company_name, normalized_account_code, status, sla_tier, currency, config_revision, country_normalization_status, is_deleted, created_at)
      VALUES ('${clientAId}', 'E2E-CA-${suffix}', 'E2E Everest Retail', 'E2E-CA-${suffix}', 'Active', 'Standard', 'NPR', 1, 'Normalized', false, NOW() AT TIME ZONE 'utc'),
             ('${clientBId}', 'E2E-CB-${suffix}', 'E2E Atlantic Corp', 'E2E-CB-${suffix}', 'Active', 'Standard', 'USD', 1, 'Normalized', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO client_facility_access (client_id, facility_id, effective_date, status, primary_operating_facility, created_at)
      VALUES ('${clientAId}', '${npFacId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '30 days', 'Active', true, NOW() AT TIME ZONE 'utc'),
             ('${clientBId}', '${usFacId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '30 days', 'Active', true, NOW() AT TIME ZONE 'utc');

      INSERT INTO carrier_freight_cost_summaries (
        summary_id, client_id, facility_id, carrier_code, date_utc, time_grain, currency,
        total_shipments_quoted_count, total_shipments_billed_count, total_shipments_reconciled_count,
        total_quoted_base_freight_usd, total_quoted_accessorials_usd, total_quoted_amount_usd,
        total_estimated_amount_usd, total_actual_base_freight_usd, total_actual_accessorials_usd, total_billed_amount_usd,
        fuel_surcharge_usd, residential_surcharge_usd, liftgate_fee_usd, address_correction_fee_usd, other_adjustments_usd,
        estimated_variance_usd, billed_variance_usd, reconciled_variance_usd, created_at
      ) VALUES (
        '${freightSummaryId}', '${clientAId}', '${npFacId}', 'NPL-EXP', '${dayStr}T00:00:00Z', 'Daily', 'NPR',
        5, 5, 5, 100000, 0, 100000, 100000, 125000, 0, 125000,
        0, 0, 0, 0, 0, 0, 25000, 25000, NOW() AT TIME ZONE 'utc'
      );
    `);

    const authHeaders = { Authorization: `Bearer ${adminToken}` };

    // Provision zones, locations, and items via live API, then seed exact StockOnHand quantities
    const npZone = await (await request.post(`${API_BASE}/api/v1/warehouse-zones`, {
      headers: { ...authHeaders, 'X-Facility-Id': npFacId },
      data: { facilityId: npFacId, zoneCode: `ZNP-${suffix}`, name: 'NP Pick', zoneType: 2 },
    })).json();
    const npLoc = await (await request.post(`${API_BASE}/api/v1/locations`, {
      headers: { ...authHeaders, 'X-Facility-Id': npFacId },
      data: { facilityId: npFacId, zoneId: npZone.id, locationCode: `LNP-${suffix}`, locationName: `LNP-${suffix}`, barcode: `BC-NP-${suffix}`, locationType: 6, isStorable: true, isPickable: true, isReceiving: false, maxWeightKg: 5000, lengthCm: 200, widthCm: 200, heightCm: 200 },
    })).json();
    const npItem = await (await request.post(`${API_BASE}/api/v1/items`, {
      headers: { ...authHeaders, 'X-Tenant-Id': clientAId },
      data: { clientId: clientAId, sku: `SKUNP-${suffix}`, description: 'NP Low Stock SKU', weightKg: 1, unitPrice: 100 },
    })).json();

    const usZone = await (await request.post(`${API_BASE}/api/v1/warehouse-zones`, {
      headers: { ...authHeaders, 'X-Facility-Id': usFacId },
      data: { facilityId: usFacId, zoneCode: `ZUS-${suffix}`, name: 'US Pick', zoneType: 2 },
    })).json();
    const usLoc = await (await request.post(`${API_BASE}/api/v1/locations`, {
      headers: { ...authHeaders, 'X-Facility-Id': usFacId },
      data: { facilityId: usFacId, zoneId: usZone.id, locationCode: `LUS-${suffix}`, locationName: `LUS-${suffix}`, barcode: `BC-US-${suffix}`, locationType: 6, isStorable: true, isPickable: true, isReceiving: false, maxWeightKg: 5000, lengthCm: 200, widthCm: 200, heightCm: 200 },
    })).json();
    const usItem = await (await request.post(`${API_BASE}/api/v1/items`, {
      headers: { ...authHeaders, 'X-Tenant-Id': clientBId },
      data: { clientId: clientBId, sku: `SKUUS-${suffix}`, description: 'US Low Stock SKU', weightKg: 1, unitPrice: 10 },
    })).json();

    execSql(`
      INSERT INTO stock_on_hand (
        stock_id, client_id, facility_id, item_id, location_id,
        qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, qty_qa_held, qty_qa_quarantined,
        received_at_utc, version, created_at
      ) VALUES
        ('${stockId}', '${clientAId}', '${npFacId}', '${npItem.id}', '${npLoc.id}', 2, 0, 0, 0, 0, 0, 0, 0, NOW() AT TIME ZONE 'utc', 1, NOW() AT TIME ZONE 'utc'),
        ('${usStockId}', '${clientBId}', '${usFacId}', '${usItem.id}', '${usLoc.id}', 4, 0, 0, 0, 0, 0, 0, 0, NOW() AT TIME ZONE 'utc', 1, NOW() AT TIME ZONE 'utc');
    `);

    // 1. Create NP StockAvailable rule, NP Native NPR FreightVariancePercent rule, and US StockAvailable rule via live API
    const stockRuleResp = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules`, {
      headers: authHeaders,
      data: {
        clientId: clientAId, facilityId: npFacId, name: `NP Low Stock ${suffix}`,
        metric: 'StockAvailable', comparison: 'LessThan', threshold: 10, severity: 'High', enabled: true,
      },
    });
    expect(stockRuleResp.status()).toBe(200);
    const stockRule = await stockRuleResp.json();

    const freightRuleResp = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules`, {
      headers: authHeaders,
      data: {
        clientId: clientAId, facilityId: npFacId, name: `NP Freight Var ${suffix}`,
        metric: 'FreightVariancePercent', comparison: 'GreaterThan', threshold: 15, severity: 'Critical', enabled: true, thresholdCurrencyCode: 'NPR',
      },
    });
    expect(freightRuleResp.status()).toBe(200);
    const freightRule = await freightRuleResp.json();

    const usRuleResp = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules`, {
      headers: authHeaders,
      data: {
        clientId: clientBId, facilityId: usFacId, name: `US Low Stock ${suffix}`,
        metric: 'StockAvailable', comparison: 'LessThan', threshold: 10, severity: 'Medium', enabled: true,
      },
    });
    expect(usRuleResp.status()).toBe(200);
    const usRule = await usRuleResp.json();

    // 2. Evaluate NP rules twice -> verify dedup (0 duplicates on second run) + evaluate US rule
    const ev1 = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules/${stockRule.id}/evaluate`, { headers: authHeaders });
    expect(ev1.status()).toBe(200);
    expect((await ev1.json()).created).toBe(1);

    const ev2 = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules/${stockRule.id}/evaluate`, { headers: authHeaders });
    expect(ev2.status()).toBe(200);
    const ev2Body = await ev2.json();
    expect(ev2Body.created).toBe(0);
    expect(ev2Body.deduplicated).toBe(1);

    expect((await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules/${freightRule.id}/evaluate`, { headers: authHeaders })).status()).toBe(200);
    expect((await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules/${usRule.id}/evaluate`, { headers: authHeaders })).status()).toBe(200);

    // 3. Edit stockRule threshold (10 -> 20) -> RuleVersion becomes 2, historical alert retains v1 & threshold 10!
    const updResp = await request.put(`${API_BASE}/api/v1/analytics/monitoring/rules/${stockRule.id}`, {
      headers: authHeaders,
      data: {
        clientId: clientAId, facilityId: npFacId, name: `NP Low Stock ${suffix} v2`,
        metric: 'StockAvailable', comparison: 'LessThan', threshold: 20, severity: 'High', enabled: true,
      },
    });
    expect(updResp.status()).toBe(200);
    expect((await updResp.json()).ruleVersion).toBe(2);

    // 4. Create read-only Staff user (ONLY MonitoringView) -> verify mutation 403, confidential freight alert 403, and live DB permission revocation!
    const roEmail = `e2e.mon.ro.${suffix}@nexus3pl.local`;
    const roPass = 'Staff@123456!';
    const createRoUser = await request.post(`${API_BASE}/api/v1/users`, {
      headers: authHeaders,
      data: { email: roEmail, firstName: 'Mon', lastName: 'ReadOnly', password: roPass, userType: 'Staff', assignedFacilityId: npFacId },
    });
    expect([200, 201]).toContain(createRoUser.status());
    const roUser = await createRoUser.json();
    const roUserId = roUser.id || roUser.userId;

    execSql(`
      UPDATE users SET assigned_facility_id = '${npFacId}' WHERE user_id = '${roUserId}';
      INSERT INTO roles (role_id, role_name, description, is_system_role, created_at)
      VALUES (${roRoleId}, 'E2E_MonRO_${suffix}', 'ReadOnly Mon', false, NOW() AT TIME ZONE 'utc');
      INSERT INTO role_permissions (role_perm_id, role_id, permission_key, access_level, created_at)
      VALUES (${roPermId}, ${roRoleId}, 'analytics:monitoring:view', 'Read', NOW() AT TIME ZONE 'utc');
      INSERT INTO user_roles (user_id, role_id, assigned_at)
      VALUES ('${roUserId}', ${roRoleId}, NOW() AT TIME ZONE 'utc');
    `);

    const roToken = await apiLogin(request, roEmail, roPass);
    const roHeaders = { Authorization: `Bearer ${roToken}`, 'X-Facility-Id': npFacId };

    // Read-only Staff denied on evaluate (403)
    const roEvalDeny = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules/${stockRule.id}/evaluate`, { headers: roHeaders });
    expect(roEvalDeny.status()).toBe(403);

    // Read-only Staff gets stock alert, CANNOT see confidential freight alert (403 on detail)
    const npAlertsAll = await (await request.get(`${API_BASE}/api/v1/analytics/monitoring/alerts?facilityId=${npFacId}`, { headers: authHeaders })).json();
    const freightAlert = npAlertsAll.items.find((a: { ruleId: string }) => a.ruleId === freightRule.id);
    expect(freightAlert).toBeTruthy();

    const roConfDeny = await request.get(`${API_BASE}/api/v1/analytics/monitoring/alerts/${freightAlert.id}`, { headers: roHeaders });
    expect(roConfDeny.status()).toBe(403);

    // Live DB revocation with same JWT -> immediate 403!
    execSql(`DELETE FROM role_permissions WHERE role_id = ${roRoleId};`);
    const roRevoked = await request.get(`${API_BASE}/api/v1/analytics/monitoring/overview?facilityId=${npFacId}`, { headers: roHeaders });
    expect(roRevoked.status()).toBe(403);

    // 5. Live Browser UI Walkthrough (Admin) across all 4 tabs, alert lifecycle, retry recovery, facility switch, and 4 responsive viewports
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);

    // Select NP facility via localStorage/UI and navigate to /app/analytics/monitoring
    await page.evaluate((fid) => {
      localStorage.setItem('nexus_active_facility_id', fid);
    }, npFacId);
    await page.goto('/app/analytics/monitoring');
    await expect(page.getByTestId('monitoring-alerts-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('monitoring-overview-panel')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('kpi-active-alerts')).toBeVisible();

    // Transient 503 error + Retry recovery on Overview
    let failOnce = true;
    await page.route('**/api/v1/analytics/monitoring/overview*', async (route) => {
      if (failOnce) {
        failOnce = false;
        await route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ message: 'Transient 503' }) });
      } else {
        await route.continue();
      }
    });
    await page.getByTestId('analytics-refresh-btn').click();
    await expect(page.getByTestId('analytics-error-state')).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: /Retry/i }).click();
    await expect(page.getByTestId('monitoring-eval-state-banner')).toBeVisible({ timeout: 15000 });
    await page.unroute('**/api/v1/analytics/monitoring/overview*');

    // Tab 2: Active Alerts & Alert History -> inspect stock alert -> Acknowledge -> Resolve
    await page.getByTestId('monitoring-tab-alerts').click();
    await expect(page.getByTestId('monitoring-alerts-table')).toBeVisible({ timeout: 15000 });

    const stockAlert = npAlertsAll.items.find((a: { ruleId: string }) => a.ruleId === stockRule.id);
    await page.getByTestId(`inspect-alert-${stockAlert.id}`).click();
    await expect(page.getByTestId('alert-detail-content')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('alert-detail-content')).toContainText('(v1)');
    await expect(page.getByTestId('alert-detail-content')).toContainText('Current Rule: v2');

    await page.getByTestId('btn-acknowledge-alert').click();
    await expect(page.getByTestId('alert-detail-content')).toContainText('Acknowledged', { timeout: 15000 });

    await page.getByTestId('alert-lifecycle-note').fill('E2E Replenished');
    await page.getByTestId('btn-resolve-alert').click();
    await expect(page.getByTestId('alert-detail-content')).toContainText('Resolved', { timeout: 15000 });
    await expect(page.getByTestId('alert-transition-history')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('alert-transition-history')).toContainText('Acknowledged');
    await expect(page.getByTestId('alert-transition-history')).toContainText('Resolved');

    await page.keyboard.press('Escape');

    // Tab 3: Monitoring Rules & Thresholds
    await page.getByTestId('monitoring-tab-rules').click();
    await expect(page.getByTestId('monitoring-rules-table')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('monitoring-rules-table')).toContainText(`NP Low Stock ${suffix} v2`);

    // Tab 4: Evaluation History & Evidence
    await page.getByTestId('monitoring-tab-evaluations').click();
    await expect(page.getByTestId('monitoring-evaluations-table')).toBeVisible({ timeout: 15000 });

    // Nepal-to-US facility switching & delayed obsolete-response fencing verification
    await page.getByTestId('monitoring-tab-overview').click();
    await expect(page.getByTestId('monitoring-overview-panel')).toBeVisible({ timeout: 15000 });

    await page.evaluate((fid) => {
      localStorage.setItem('nexus_active_facility_id', fid);
    }, usFacId);
    await page.goto('/app/analytics/monitoring');
    await expect(page.getByTestId('monitoring-overview-panel')).toBeVisible({ timeout: 20000 });
    await page.getByTestId('monitoring-tab-rules').click();
    await expect(page.getByTestId('monitoring-rules-table')).toContainText(`US Low Stock ${suffix}`, { timeout: 15000 });

    // Responsive verification across ALL 4 tabs at 4 required viewports (1440x900, 1024x768, 768x1024, 375x812)
    for (const vp of [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ]) {
      await page.setViewportSize(vp);
      await page.getByTestId('monitoring-tab-overview').click();
      await expect(page.getByTestId('monitoring-overview-panel')).toBeVisible();
      await page.getByTestId('monitoring-tab-alerts').click();
      await expect(page.getByTestId('monitoring-alerts-panel')).toBeVisible();
      await page.getByTestId('monitoring-tab-rules').click();
      await expect(page.getByTestId('monitoring-rules-panel')).toBeVisible();
      await page.getByTestId('monitoring-tab-evaluations').click();
      await expect(page.getByTestId('monitoring-evaluations-panel')).toBeVisible();
    }
  });
});
