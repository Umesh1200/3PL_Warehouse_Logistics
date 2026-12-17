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
  const selector = page.locator('select[aria-label="Select Active Warehouse Facility"]');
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
    test.setTimeout(120000);
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const authHeaders = { Authorization: `Bearer ${adminToken}` };
    const suffix = randomUUID().replace(/-/g, '').slice(0, 6).toUpperCase();
    const dayStr = new Date().toISOString().slice(0, 10);

    // 1. Seed NP & US Facilities via live API
    const npFacResp = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: authHeaders,
      data: {
        facilityCode: `E757NP${suffix}`,
        name: `E757 Kathmandu Hub ${suffix}`,
        countryCode: 'NP',
        timezone: 'Asia/Kathmandu',
        defaultCurrencyCode: 'NPR',
        addressLine1: 'Ring Road 12',
        city: 'Kathmandu',
        stateOrProvince: 'Bagmati',
        postalCode: '44600',
      },
    });
    expect(npFacResp.ok(), `Failed creating NP facility: ${await npFacResp.text()}`).toBe(true);
    const npFac = await npFacResp.json();
    const npFacId: string = npFac.id;

    const usFacResp = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: authHeaders,
      data: {
        facilityCode: `E757US${suffix}`,
        name: `E757 New York Hub ${suffix}`,
        countryCode: 'US',
        timezone: 'America/New_York',
        defaultCurrencyCode: 'USD',
        addressLine1: '100 Harbor Way',
        city: 'New York',
        stateOrProvince: 'NY',
        postalCode: '10001',
      },
    });
    expect(usFacResp.ok(), `Failed creating US facility: ${await usFacResp.text()}`).toBe(true);
    const usFac = await usFacResp.json();
    const usFacId: string = usFac.id;

    // 2. Seed client & active client_facility_access + worker user + warehouse zone/location/item via API/SQL
    const clientAId = randomUUID();
    execSql(`
      INSERT INTO clients (client_id, account_code, company_name, normalized_account_code, status, sla_tier, currency, config_revision, country_normalization_status, is_deleted, created_at)
      VALUES ('${clientAId}', 'E757-CA-${suffix}', 'E757 Everest Retail', 'E757-CA-${suffix}', 'Active', 'Standard', 'NPR', 1, 'Normalized', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO client_facility_access (access_id, client_id, facility_id, effective_date, status, primary_operating_facility, config_revision, created_at)
      VALUES (gen_random_uuid(), '${clientAId}', '${npFacId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '10 days', 'Active', true, 1, NOW() AT TIME ZONE 'utc'),
             (gen_random_uuid(), '${clientAId}', '${usFacId}', (NOW() AT TIME ZONE 'utc') - INTERVAL '10 days', 'Active', false, 1, NOW() AT TIME ZONE 'utc');
    `);

    const workerResp = await request.post(`${API_BASE}/api/v1/users`, {
      headers: authHeaders,
      data: {
        email: `e757.worker.${suffix.toLowerCase()}@3pl.test`,
        password: 'User123!@#',
        firstName: 'Binod',
        lastName: 'Adhikari',
        userType: 'Staff',
        assignedFacilityId: npFacId,
      },
    });
    expect(workerResp.ok(), `Failed creating worker user: ${await workerResp.text()}`).toBe(true);
    const opUser = await workerResp.json();

    const npZoneResp = await request.post(`${API_BASE}/api/v1/warehouse-zones`, {
      headers: { ...authHeaders, 'X-Facility-Id': npFacId },
      data: { facilityId: npFacId, zoneCode: `Z757-${suffix}`, name: 'NP Zone', zoneType: 2 },
    });
    expect(npZoneResp.ok()).toBe(true);
    const npZone = await npZoneResp.json();

    const npLocResp = await request.post(`${API_BASE}/api/v1/locations`, {
      headers: { ...authHeaders, 'X-Facility-Id': npFacId },
      data: {
        facilityId: npFacId, zoneId: npZone.id,
        locationCode: `L757-${suffix}`, locationName: `L757-${suffix}`, barcode: `BC757-${suffix}`,
        locationType: 6, isStorable: true, isPickable: true, isReceiving: false,
        maxWeightKg: 5000, lengthCm: 200, widthCm: 200, heightCm: 200,
      },
    });
    expect(npLocResp.ok()).toBe(true);
    const npLoc = await npLocResp.json();

    const npItemResp = await request.post(`${API_BASE}/api/v1/items`, {
      headers: { ...authHeaders, 'X-Tenant-Id': clientAId },
      data: { clientId: clientAId, sku: `E757SKU${suffix}`, description: 'E757 Himalayan Item', weightKg: 1.5, unitPrice: 120 },
    });
    expect(npItemResp.ok()).toBe(true);
    const npItem = await npItemResp.json();

    // 3. Seed schema-verified analytical & operational fixtures for Control Tower + Decision Intelligence
    const orderId = randomUUID();
    const orderLineId = randomUUID();
    const stockId = randomUUID();
    const allocId = randomUUID();
    const waveId = randomUUID();

    execSql(`
      INSERT INTO stock_on_hand (
        stock_id, client_id, facility_id, item_id, location_id,
        qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, qty_qa_held, qty_qa_quarantined,
        version, created_at
      ) VALUES (
        '${stockId}', '${clientAId}', '${npFacId}', '${npItem.id}', '${npLoc.id}',
        2, 100, 0, 0, 0, 0, 0, 0, 1, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO outbound_orders (
        order_id, client_id, facility_id, order_number, order_type, customer_name, service_level, carrier_code,
        status, delivery_status, priority, order_date_utc, required_ship_date_utc, version, is_deleted, created_at
      ) VALUES (
        '${orderId}', '${clientAId}', '${npFacId}', 'E757-ORD-${suffix}', 'SalesOrder', 'Pokhara Mart',
        'StandardGround', 'NPL-AIR', 'Allocated', 'PendingHandover', 1,
        (NOW() AT TIME ZONE 'utc') - INTERVAL '8 hours', (NOW() AT TIME ZONE 'utc') - INTERVAL '30 minutes',
        1, false, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO outbound_order_lines (
        line_id, order_id, line_number, item_id, quantity_ordered, quantity_allocated, quantity_shipped,
        status, version, is_deleted
      ) VALUES (
        '${orderLineId}', '${orderId}', 1, '${npItem.id}', 100, 100, 0, 'Allocated', 1, false
      );

      INSERT INTO inventory_allocations (
        allocation_id, client_id, facility_id, order_id, line_id, stock_id, item_id, location_id,
        quantity_requested, quantity_allocated, quantity_released, quantity_picked, status, strategy_used,
        allocated_at_utc, version, is_deleted, created_at
      ) VALUES (
        '${allocId}', '${clientAId}', '${npFacId}', '${orderId}', '${orderLineId}', '${stockId}', '${npItem.id}', '${npLoc.id}',
        100, 100, 0, 0, 'Active', 'FIFO', NOW() AT TIME ZONE 'utc', 1, false, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO pick_waves (
        pick_wave_id, client_id, facility_id, wave_number, wave_type, status, priority, version, is_deleted, created_at
      ) VALUES (
        '${waveId}', '${clientAId}', '${npFacId}', 'E757-WV-${suffix}', 'BatchPick', 'Released', 1, 1, false, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO pick_tasks (
        pick_task_id, client_id, facility_id, pick_wave_id, order_id, line_id, allocation_id, stock_id, item_id, source_location_id,
        quantity_to_pick, quantity_picked, pick_sequence, status, version, is_deleted, created_at
      ) VALUES (
        gen_random_uuid(), '${clientAId}', '${npFacId}', '${waveId}', '${orderId}', '${orderLineId}', '${allocId}', '${stockId}', '${npItem.id}', '${npLoc.id}',
        100, 20, 1, 'Pending', 1, false, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO packing_sessions (
        session_id, client_id, facility_id, packing_station_location_id, outbound_order_id, operator_user_id,
        started_at_utc, status, is_deleted, created_at
      )
      SELECT gen_random_uuid(), '${clientAId}', '${npFacId}', '${npLoc.id}', '${orderId}', '${opUser.id}',
             (NOW() AT TIME ZONE 'utc') - INTERVAL '135 minutes', 'Active', false, NOW() AT TIME ZONE 'utc'
      FROM generate_series(1, 6);

      INSERT INTO shipments (
        shipment_id, client_id, facility_id, shipment_number, carrier_code, carrier_service_level,
        status, delivery_status, custody_status, total_packages_count, total_weight_kg, total_volume_cm3,
        version, is_deleted, snapshot_captured_at_utc, created_at
      )
      SELECT gen_random_uuid(), '${clientAId}', '${npFacId}', 'E757-SHP-' || gs || '-${suffix}', 'NPL-AIR', 'StandardGround',
             'ReadyForDispatch', 'PendingHandover', 'Unassigned', 1, 2.0, 1000.0, 1, false,
             (NOW() AT TIME ZONE 'utc') - INTERVAL '110 minutes', (NOW() AT TIME ZONE 'utc') - INTERVAL '110 minutes'
      FROM generate_series(1, 6) AS gs;

      INSERT INTO hourly_facility_throughput_snapshots (
        snapshot_id, facility_id, hour_timestamp_utc,
        orders_received_count, orders_allocated_count, lines_picked_count, units_picked_count, cartons_packed_count,
        orders_dispatched_count, packages_dispatched_count, inbound_pallets_received_count, inbound_putaway_completed_count, returns_inspected_count,
        active_worker_headcount, total_labor_hours, pick_duration_hours, putaway_duration_hours,
        units_per_labor_hour, putaway_per_labor_hour, average_cycle_time_hours, same_day_dispatch_adherence_percent,
        eligible_cutoff_count, same_day_dispatched_count, total_cycle_hours_sum, total_cycle_orders_count,
        projection_version, created_at
      ) VALUES (
        gen_random_uuid(), '${npFacId}', date_trunc('hour', NOW() AT TIME ZONE 'utc'),
        12, 10, 20, 120, 8, 5, 10, 2, 2, 0,
        4, 4.0, 3.0, 1.0, 40.0, 2.0, 1.5, 90.0,
        10, 9, 7.5, 5, 1, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO daily_inventory_aging_snapshots (
        snapshot_id, client_id, facility_id, location_id, location_code, item_id, sku, snapshot_date_utc,
        holding_status, qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, quantity_on_hand,
        occupied_cbm, pallet_footprint, receipt_age_days, last_movement_age_days, last_demand_age_days, days_until_expiry, holding_duration_days,
        aging_bucket, velocity_category, source_inventory_reference, currency,
        daily_holding_cost, accrued_holding_cost, unit_cost, total_inventory_value,
        has_missing_dimensions_fallback, is_aged, is_critical_expiry, is_dead_stock, is_dormant, is_expired, is_near_expiry, is_non_moving, is_slow_moving,
        created_at
      ) VALUES (
        gen_random_uuid(), '${clientAId}', '${npFacId}', '${npLoc.id}', '${npLoc.locationCode}', '${npItem.id}', 'E757SKU${suffix}', '${dayStr}'::date,
        'Available', 20, 0, 0, 0, 0, 0, 20,
        1.0, 1.0, 5, 2, 2, 4, 5,
        'Current_0_30', 'FastMoving', 'E2E-SEED', 'NPR',
        1.0, 5.0, 120.0, 2400.0,
        false, false, true, false, false, false, true, false, false,
        NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO worker_task_execution_logs (
        execution_log_id, facility_id, worker_user_id, task_id, activity_type, department,
        units_processed, lines_processed, pallets_processed, cartons_processed,
        actual_duration_seconds, standard_duration_seconds, variance_seconds, efficiency_percent, travel_distance_meters,
        complexity, equipment, hourly_wage_rate, calculated_labor_cost, standard_profile_version,
        started_at_utc, completed_at_utc, created_at
      ) VALUES (
        gen_random_uuid(), '${npFacId}', '${opUser.id}', gen_random_uuid(), 'Picking', 'Outbound',
        80, 10, 0, 2, 7200, 7200, 0, 100, 100,
        'Standard', 'ManualCart', 0, 0, 1,
        (NOW() AT TIME ZONE 'utc') - INTERVAL '3 hours', (NOW() AT TIME ZONE 'utc') - INTERVAL '1 hour', NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO daily_carrier_performance_records (
        record_id, carrier_code, carrier_service_level, facility_id, client_id, date_utc, time_grain,
        dispatched_shipments_count, delivered_shipments_count, in_transit_shipments_count, overdue_in_transit_count,
        completed_delivery_outcomes_count, on_time_delivered_count, late_delivered_count, first_attempt_delivered_count, delivery_exceptions_count,
        total_transit_days_sum, average_transit_days, projection_version, created_at
      ) VALUES (
        gen_random_uuid(), 'NPL-AIR', 'StandardGround', '${npFacId}', '${clientAId}', '${dayStr}'::date, 'Daily',
        6, 4, 2, 0, 4, 4, 0, 4, 0, 6.0, 1.5, 1, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO daily_client_profitability_partitions (
        partition_id, client_id, facility_id, date_utc, currency_code,
        allocation_driver_unit, allocation_policy_identity, allocation_policy_version, calculated_at_utc,
        has_revenue_evidence, has_authoritative_cost_evidence, has_estimated_cost_evidence,
        net_operating_revenue, total_authoritative_cost, authoritative_contribution, partial_contribution_margin_percent,
        allocated_authoritative_idle_cost, allocated_authoritative_labor_cost, allocation_denominator,
        credit_note_count, credit_notes_revenue_deducted, credit_notes_tax_reversed, direct_transportation_cost,
        disputed_invoice_subtotal, draft_invoice_subtotal_excluded, driver_quantity,
        estimated_idle_labor_cost, estimated_uninvoiced_freight_cost, freight_revenue, handling_revenue,
        issued_invoice_count, outstanding_receivables_balance, payments_received_not_new_revenue,
        posted_invoice_subtotal, storage_revenue, tax_collected_excluded, total_separately_tracked_estimated_cost,
        unattributed_invoice_revenue, unattributed_revenue_adjustment, unbilled_rated_revenue,
        unresolved_tax_credit_notes_amount, unresolved_tax_credit_notes_count, valuation_completeness_status,
        vas_revenue, voided_invoice_subtotal_excluded, created_at
      ) VALUES (
        gen_random_uuid(), '${clientAId}', '${npFacId}', '${dayStr}'::date, 'NPR',
        'Units', 'CanonicalAllocation', 2, NOW() AT TIME ZONE 'utc',
        true, true, false,
        5000.0, 6500.0, -1500.0, -30.0,
        0, 0, 1, 0, 0, 0, 6500.0,
        0, 0, 1, 0, 0, 0, 5000.0,
        1, 0, 0, 5000.0, 0, 0, 0,
        0, 0, 0, 0, 0, 'PartialContribution',
        0, 0, NOW() AT TIME ZONE 'utc'
      );
    `);

    // Create and evaluate Monitoring Rule via live API so active MonitoringAlert exists
    const ruleResp = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules`, {
      headers: authHeaders,
      data: {
        clientId: clientAId, facilityId: npFacId, name: `E757 Low Stock ${suffix}`,
        metric: 'StockAvailable', comparison: 'LessThan', threshold: 10, severity: 'Critical', enabled: true,
      },
    });
    expect(ruleResp.status(), `Rule creation failed: ${await ruleResp.text()}`).toBe(200);
    const createdRule = await ruleResp.json();
    const evalResp = await request.post(`${API_BASE}/api/v1/analytics/monitoring/rules/${createdRule.id}/evaluate`, {
      headers: authHeaders,
    });
    expect(evalResp.status(), `Rule evaluate failed: ${await evalResp.text()}`).toBe(200);

    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await selectFacilityByCode(page, `E757NP${suffix}`);

    // 1. Control Tower extended panels (/app/dashboard)
    await expect(page.getByTestId('control-tower-dashboard')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('bottlenecks-card')).toContainText('Critical');
    await expect(page.getByTestId('bottlenecks-card')).toContainText('Asia/Kathmandu');
    await expect(page.getByTestId('ct-sla-panel')).toContainText(`E757-ORD-${suffix}`);
    await expect(page.getByTestId('ct-hourly-pacing-panel')).toContainText('120');
    await expect(page.getByTestId('ct-multi-facility-panel')).toContainText(`E757NP${suffix}`);

    // 2. Navigate via Decision Intelligence callout to /app/analytics/decisions
    await page.getByTestId('ct-open-decisions-link').click();
    await page.waitForURL('**/app/analytics/decisions', { timeout: 20000 });
    await expect(page.getByTestId('decision-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('decisions-recommendations-list')).toContainText(`E757SKU${suffix}`);
    await expect(page.getByTestId('decisions-recommendations-list')).toContainText('NPR Partition');
    await expect(page.getByTestId('decisions-recommendations-list')).toContainText(`E757 Low Stock ${suffix}`);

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
    await selectFacilityByCode(page, `E757US${suffix}`);
    await expect(page.getByTestId('analytics-active-facility')).toContainText('America/New_York');
    await expect(page.getByTestId('decisions-recommendations-list')).not.toContainText(`E757SKU${suffix}`);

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
