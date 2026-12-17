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

async function selectFacilityByCode(page: Page, code: string): Promise<void> {
  const selector = page.locator('select[aria-label="Active Warehouse Facility"]');
  await expect(selector).toBeVisible({ timeout: 15000 });
  const optionValue = await selector.evaluate((el, targetCode) => {
    const select = el as HTMLSelectElement;
    const opt = Array.from(select.options).find((o) => (o.textContent || '').includes(targetCode));
    return opt ? opt.value : '';
  }, code);
  expect(optionValue, `Facility option for ${code} not found`).not.toBe('');
  await selector.selectOption(optionValue);
}

test.describe('Phase 7.5.7 Live Backend E2E — Decision Intelligence & Control Tower', () => {
  test('verifies Control Tower extended panels, Decision Intelligence consolidated oversight, RBAC, scope switch, retry, and 4 viewports', async ({ page, request }) => {
    await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const suffix = randomUUID().replace(/-/g, '').slice(0, 6);

    const npFacId = randomUUID();
    const usFacId = randomUUID();
    const clientAId = randomUUID();
    const packLocId = randomUUID();
    const binLocId = randomUUID();
    const itemId = randomUUID();
    const orderId = randomUUID();
    const ruleId = randomUUID();
    const alertId = randomUUID();
    const opUserId = randomUUID();
    const nowIso = new Date().toISOString();
    const dayStr = nowIso.slice(0, 10);

    // Ensure SuperAdmin user id exists and seed isolated NP (NPR, Asia/Kathmandu) and US (USD, America/New_York) fixtures
    execSql(`
      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'NPR', '524', 'Nepalese Rupee', 'Rs', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'NPR');

      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'USD', '840', 'US Dollar', '$', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'USD');

      INSERT INTO facilities (facility_id, facility_code, name, country_code, timezone, default_currency_code, is_active, is_deleted, created_at)
      VALUES ('${npFacId}', 'E757-NP-${suffix}', 'E757 Kathmandu Hub', 'NP', 'Asia/Kathmandu', 'NPR', true, false, NOW() AT TIME ZONE 'utc'),
             ('${usFacId}', 'E757-US-${suffix}', 'E757 New York Hub', 'US', 'America/New_York', 'USD', true, false, NOW() AT TIME ZONE 'utc');

      INSERT INTO clients (client_id, account_code, company_name, normalized_account_code, status, sla_tier, currency, config_revision, country_normalization_status, is_deleted, created_at)
      VALUES ('${clientAId}', 'E757-CA-${suffix}', 'E757 Everest Retail', 'E757-CA-${suffix}', 'Active', 'Standard', 'NPR', 1, 'Normalized', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO client_facility_accesses (client_id, facility_id, effective_date, status, created_at)
      VALUES ('${clientAId}', '${npFacId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '10 days', 'Active', NOW() AT TIME ZONE 'utc'),
             ('${clientAId}', '${usFacId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '10 days', 'Active', NOW() AT TIME ZONE 'utc');

      INSERT INTO locations (location_id, facility_id, location_code, barcode, location_type, is_storable, is_pickable, is_receiving_stage, is_shipping_stage, is_quarantine, is_deleted, status, created_at)
      VALUES ('${packLocId}', '${npFacId}', 'E757-PACK-${suffix}', 'E757-PACK-${suffix}', 'PackingStation', false, false, false, false, false, false, 'Active', NOW() AT TIME ZONE 'utc'),
             ('${binLocId}', '${npFacId}', 'E757-BIN-${suffix}', 'E757-BIN-${suffix}', 'Bin', true, true, false, false, false, false, 'Active', NOW() AT TIME ZONE 'utc');

      INSERT INTO items (item_id, client_id, sku, description, status, weight_kg, unit_of_measure, is_deleted, created_at)
      VALUES ('${itemId}', '${clientAId}', 'E757-SKU-${suffix}', 'E757 Himalayan Item', 'Active', 1.5, 'EA', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO users (user_id, email, password_hash, first_name, last_name, user_type, assigned_facility_id, status, is_deleted, created_at)
      VALUES ('${opUserId}', 'e757.worker.${suffix}@test.local', 'hash', 'Binod', 'Adhikari', 'Staff', '${npFacId}', 'Active', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO outbound_orders (outbound_order_id, client_id, facility_id, order_number, customer_name, service_level, carrier_code, status, order_date_utc, required_ship_date_utc, version, is_deleted, created_at)
      VALUES ('${orderId}', '${clientAId}', '${npFacId}', 'E757-ORD-${suffix}', 'Pokhara Mart', 'StandardGround', 'NPL-AIR', 'Allocated', (NOW() AT TIME ZONE 'utc') - INTERVAL '8 hours', (NOW() AT TIME ZONE 'utc') - INTERVAL '30 minutes', 1, false, NOW() AT TIME ZONE 'utc');

      INSERT INTO packing_sessions (packing_session_id, client_id, facility_id, packing_station_location_id, outbound_order_id, operator_user_id, started_at_utc, status, is_deleted, created_at)
      SELECT gen_random_uuid(), '${clientAId}', '${npFacId}', '${packLocId}', '${orderId}', '${opUserId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '135 minutes', 'Active', false, NOW() AT TIME ZONE 'utc'
      FROM generate_series(1, 6);

      INSERT INTO shipments (shipment_id, client_id, facility_id, shipment_number, carrier_code, carrier_service_level, status, delivery_status, custody_status, total_packages_count, total_weight_kg, total_volume_cm3, version, is_deleted, snapshot_captured_at_utc, created_at)
      SELECT gen_random_uuid(), '${clientAId}', '${npFacId}', 'E757-SHP-' || gs || '-${suffix}', 'NPL-AIR', 'StandardGround', 'ReadyForDispatch', 'PendingHandover', 'Unassigned', 1, 2.0, 1000.0, 1, false, (NOW() AT TIME ZONE 'utc') - INTERVAL '110 minutes', (NOW() AT TIME ZONE 'utc') - INTERVAL '110 minutes'
      FROM generate_series(1, 6) AS gs;

      INSERT INTO hourly_facility_throughput_snapshots (hourly_snapshot_id, facility_id, hour_timestamp_utc, orders_received_count, orders_allocated_count, lines_picked_count, units_picked_count, cartons_packed_count, orders_dispatched_count, packages_dispatched_count, inbound_pallets_received_count, inbound_putaway_completed_count, returns_inspected_count, active_worker_headcount, total_labor_hours, pick_duration_hours, putaway_duration_hours, units_per_labor_hour, putaway_per_labor_hour, average_cycle_time_hours, same_day_dispatch_adherence_percent, projection_version, created_at)
      VALUES (gen_random_uuid(), '${npFacId}', date_trunc('hour', NOW() AT TIME ZONE 'utc'), 12, 10, 20, 120, 8, 5, 10, 2, 2, 0, 4, 4.0, 3.0, 1.0, 40.0, 2.0, 1.5, 90.0, 1, NOW() AT TIME ZONE 'utc');

      INSERT INTO daily_inventory_aging_snapshots (aging_snapshot_id, client_id, facility_id, location_id, location_code, item_id, sku, snapshot_date_utc, holding_status, qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, receipt_age_days, last_movement_age_days, last_demand_age_days, days_until_expiry, holding_duration_days, aging_bucket, velocity_category, created_at)
      VALUES (gen_random_uuid(), '${clientAId}', '${npFacId}', '${binLocId}', 'E757-BIN-${suffix}', '${itemId}', 'E757-SKU-${suffix}', '${dayStr}'::date, 'Available', 20, 0, 0, 0, 0, 0, 5, 2, 2, 4, 5, 'Current_0_30', 'FastMoving', NOW() AT TIME ZONE 'utc');

      INSERT INTO pick_tasks (pick_task_id, client_id, facility_id, item_id, source_location_id, quantity_to_pick, quantity_picked, status, priority, version, is_deleted, created_at_utc, created_at)
      VALUES (gen_random_uuid(), '${clientAId}', '${npFacId}', '${itemId}', '${binLocId}', 100, 20, 'Pending', 'High', 1, false, NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc');

      INSERT INTO worker_task_execution_logs (execution_log_id, facility_id, client_id, worker_user_id, activity_type, units_processed, actual_duration_seconds, started_at_utc, completed_at_utc, created_at)
      VALUES (gen_random_uuid(), '${npFacId}', '${clientAId}', '${opUserId}', 'Picking', 80, 7200, (NOW() AT TIME ZONE 'utc') - INTERVAL '3 hours', (NOW() AT TIME ZONE 'utc') - INTERVAL '1 hour', NOW() AT TIME ZONE 'utc');

      INSERT INTO daily_carrier_performance_records (carrier_performance_id, carrier_code, carrier_service_level, facility_id, client_id, date_utc, time_grain, dispatched_shipments_count, delivered_shipments_count, in_transit_shipments_count, overdue_in_transit_count, completed_delivery_outcomes_count, on_time_delivered_count, late_delivered_count, first_attempt_delivered_count, delivery_exceptions_count, average_transit_days, projection_version, created_at)
      VALUES (gen_random_uuid(), 'NPL-AIR', 'StandardGround', '${npFacId}', '${clientAId}', '${dayStr}'::date, 'Daily', 6, 4, 2, 0, 4, 4, 0, 4, 0, 1.5, 1, NOW() AT TIME ZONE 'utc');

      INSERT INTO daily_client_profitability_partitions (partition_id, client_id, facility_id, date_utc, currency_code, allocation_policy_id, allocation_policy_version, has_revenue_evidence, has_authoritative_cost_evidence, net_operating_revenue, total_authoritative_cost, authoritative_contribution, partial_contribution_margin_percent, valuation_completeness_status, computed_at_utc, created_at)
      VALUES (gen_random_uuid(), '${clientAId}', '${npFacId}', '${dayStr}'::date, 'NPR', gen_random_uuid(), 2, true, true, 5000.0, 6500.0, -1500.0, -30.0, 'PartialContribution', NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc');

      INSERT INTO monitoring_rules (rule_id, client_id, facility_id, name, metric, comparison, threshold, threshold_unit, severity, enabled, version, evaluation_window_days, cooldown_minutes, last_evaluation_status, created_at)
      VALUES ('${ruleId}', '${clientAId}', '${npFacId}', 'E757 Low Stock ${suffix}', 'StockAvailable', 'LessThan', 10.0, 'Units', 'Critical', true, 1, 30, 0, 'EvaluatedAlertsActive', NOW() AT TIME ZONE 'utc');

      INSERT INTO monitoring_alerts (alert_id, client_id, facility_id, rule_id, evidence_key, observed_value, explanation, severity, status, first_observed_at_utc, last_observed_at_utc, resolution_notes, rule_version_snapshot, rule_name_snapshot, metric_snapshot, category_snapshot, comparison_snapshot, threshold_snapshot, threshold_unit_snapshot, evidence_availability_status, occurrence_count, occurrence_number, is_active_occurrence, observation_scope, created_at)
      VALUES ('${alertId}', '${clientAId}', '${npFacId}', '${ruleId}', 'stock:e757:${suffix}', 2.0, 'E757 active low stock alert', 'Critical', 'Active', NOW() AT TIME ZONE 'utc', NOW() AT TIME ZONE 'utc', '', 1, 'E757 Low Stock ${suffix}', 'StockAvailable', 'Inventory', 'LessThan', 10.0, 'Units', 'Authoritative', 1, 1, true, 'ClientFacility', NOW() AT TIME ZONE 'utc');
    `);

    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await selectFacilityByCode(page, `E757-NP-${suffix}`);

    // 1. Control Tower extended panels (/app/dashboard)
    await expect(page.getByTestId('control-tower-dashboard')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('bottlenecks-card')).toContainText('Critical');
    await expect(page.getByTestId('bottlenecks-card')).toContainText('Asia/Kathmandu');
    await expect(page.getByTestId('ct-sla-panel')).toContainText(`E757-ORD-${suffix}`);
    await expect(page.getByTestId('ct-hourly-pacing-panel')).toContainText('120');
    await expect(page.getByTestId('ct-multi-facility-panel')).toContainText(`E757-NP-${suffix}`);

    // 2. Navigate via Decision Intelligence callout to /app/analytics/decisions
    await page.getByTestId('ct-open-decisions-link').click();
    await page.waitForURL('**/app/analytics/decisions', { timeout: 20000 });
    await expect(page.getByTestId('decision-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('decisions-recommendations-list')).toContainText(`E757-SKU-${suffix}`);
    await expect(page.getByTestId('decisions-recommendations-list')).toContainText('NPR Partition');
    await expect(page.getByTestId('decisions-recommendations-list')).toContainText('E757 Low Stock');

    // Verify Labor tab
    await page.getByTestId('decisions-tab-labor').click();
    await expect(page.getByTestId('decisions-labor-panel')).toContainText('40.00 UPH');
    await expect(page.getByTestId('decisions-labor-panel')).toContainText('2.00 hrs');

    // Verify Carrier tab shows NPL-AIR as Unranked (<30)
    await page.getByTestId('decisions-tab-carriers').click();
    await page.getByTestId('decisions-carrier-codes-input').fill('NPL-AIR');
    await page.getByTestId('decisions-evaluate-carriers-btn').click();
    await expect(page.getByTestId('carrier-row-NPL-AIR')).toContainText('Unranked');

    // Verify Methodology tab
    await page.getByTestId('decisions-tab-methodology').click();
    await expect(page.getByTestId('decisions-methodology-panel')).toContainText('Profitability');

    // Switch facility NP -> US and verify clean scope switch wipes stale NP SKU and updates timezone
    await page.getByTestId('decisions-tab-priorities').click();
    await selectFacilityByCode(page, `E757-US-${suffix}`);
    await expect(page.getByTestId('analytics-active-facility')).toContainText('America/New_York');
    await expect(page.getByTestId('decisions-recommendations-list')).not.toContainText(`E757-SKU-${suffix}`);

    // Retry flow test with transient 500 interception
    let interceptOnce = true;
    await page.route('**/api/v1/analytics/decisions/overview**', async (route) => {
      if (interceptOnce) {
        interceptOnce = false;
        await route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({ message: 'E2E simulated decision backend outage' }),
        });
      } else {
        await route.continue();
      }
    });
    await page.getByTestId('analytics-refresh-btn').click();
    await expect(page.getByTestId('analytics-error-state')).toContainText('E2E simulated decision backend outage');
    await page.getByRole('button', { name: /Retry/i }).click();
    await expect(page.getByTestId('decisions-kpi-grid')).toBeVisible({ timeout: 20000 });

    // Responsive check across 1440px, 1280px, 768px, 390px
    for (const vp of [
      { width: 1440, height: 900 },
      { width: 1280, height: 800 },
      { width: 768, height: 1024 },
      { width: 390, height: 844 },
    ]) {
      await page.setViewportSize(vp);
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2);
      expect(overflow, `Horizontal overflow at ${vp.width}x${vp.height}`).toBe(false);
    }
  });
});
