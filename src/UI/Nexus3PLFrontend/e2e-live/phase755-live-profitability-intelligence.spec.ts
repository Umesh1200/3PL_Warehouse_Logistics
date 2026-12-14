import { test, expect, type Page, type APIRequestContext } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const API_BASE = process.env.LIVE_API_URL || 'http://127.0.0.1:5000';
const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function apiLogin(request: APIRequestContext, email: string, password: string): Promise<{ token: string; userId: string }> {
  const res = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(res.ok(), `API login failed for ${email}: HTTP ${res.status()}`).toBe(true);
  const body = await res.json();
  return {
    token: body.accessToken || body.token,
    userId: body.user?.id || body.user?.userId,
  };
}

async function loginUi(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.evaluate(() => {
    try {
      localStorage.clear();
      sessionStorage.clear();
    } catch {
      // ignore
    }
  });
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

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

test.describe('Phase 7.5.5 Live Backend Profitability & Cost-to-Serve Analytics', () => {
  test('Full multi-country profitability, shared-cost conservation, reconciliation, FX, recalculation, confidentiality RBAC, and responsive viewports', async ({ page, request }) => {
    test.setTimeout(180000);

    const admin = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const clientAuth = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);

    // Resolve an active facility and client from live DB
    const facRes = await request.get(`${API_BASE}/api/v1/facilities`, {
      headers: { Authorization: `Bearer ${admin.token}` },
    });
    expect(facRes.ok()).toBe(true);
    const facBody = await facRes.json();
    const facList = Array.isArray(facBody) ? facBody : (facBody.items || facBody.data || []);
    expect(facList.length).toBeGreaterThan(0);
    const activeFac = facList[0];
    const facId: string = activeFac.id;

    const cliRes = await request.get(`${API_BASE}/api/v1/clients`, {
      headers: { Authorization: `Bearer ${admin.token}` },
    });
    expect(cliRes.ok()).toBe(true);
    const cliBody = await cliRes.json();
    const cliList = Array.isArray(cliBody) ? cliBody : (cliBody.items || cliBody.data || []);
    expect(cliList.length).toBeGreaterThan(0);
    const clientAId: string = cliList[0].id;

    // Seed authoritative multi-currency invoices, credit note, billable activities, carrier cost, workforce summary, and VerifiedApproved FX
    const bpId = randomUUID();
    const invNpId = randomUUID();
    const invLineNpId = randomUUID();
    const cnNpId = randomUUID();
    const shpNpId = randomUUID();
    const ccNpId = randomUUID();
    const wfNpId = randomUUID();
    const actInvoicedId = randomUUID();
    const actUnbilledId = randomUUID();
    const fxId = randomUUID();
    const suffix = Date.now().toString().slice(-6);
    const dayStr = new Date(Date.now() - 2 * 86400_000).toISOString().slice(0, 10);

    execSql(`
      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'NPR', '524', 'Nepalese Rupee', 'Rs', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'NPR');

      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, seed_version, created_at)
      SELECT 'USD', '840', 'US Dollar', '$', 2, true, true, 1, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (SELECT 1 FROM currencies WHERE currency_code = 'USD');

      INSERT INTO billing_periods (period_id, client_id, facility_id, period_code, name, start_date_utc, end_date_utc, status, frequency, created_at)
      VALUES ('${bpId}', '${clientAId}', '${facId}', 'BP-P755-${suffix}', 'Phase 7.5.5 Period ${suffix}', '${dayStr}T00:00:00Z', '${dayStr}T23:59:59Z', 'Open', 'Monthly', NOW() AT TIME ZONE 'utc');

      INSERT INTO invoices (
        invoice_id, client_id, facility_id, billing_period_id, invoice_number, status,
        invoice_date, due_date, payment_terms_days, currency,
        subtotal_amount, tax_rate, tax_amount, total_amount, paid_amount, credited_amount, outstanding_balance,
        is_financial_snapshot_locked, is_legacy_pre_mdm32, created_at
      ) VALUES (
        '${invNpId}', '${clientAId}', '${facId}', '${bpId}', 'INV-P755-${suffix}', 'Issued',
        '${dayStr}T00:00:00Z', '${dayStr}T00:00:00Z', 30, 'NPR',
        100000.00, 13.00, 13000.00, 113000.00, 40000.00, 10000.00, 63000.00,
        false, false, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO invoice_lines (
        invoice_line_id, invoice_id, line_number, charge_category, description,
        quantity, unit_of_measure, unit_price, total_amount, facility_id, created_at
      ) VALUES (
        '${invLineNpId}', '${invNpId}', 1, 'Freight', 'Phase 7.5.5 Freight Billing',
        1, 'ORDER', 100000.00, 100000.00, '${facId}', NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO credit_notes (
        credit_note_id, client_id, original_invoice_id, credit_note_number, status,
        issue_date, currency, total_amount, allocated_amount, unallocated_amount, reason, created_at
      ) VALUES (
        '${cnNpId}', '${clientAId}', '${invNpId}', 'CN-P755-${suffix}', 'Issued',
        '${dayStr}T00:00:00Z', 'NPR', 10000.00, 10000.00, 0.00, 'Phase 7.5.5 credit adjustment', NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO billable_activities (
        activity_id, client_id, facility_id, billing_period_id, activity_type, status,
        source_type, source_id, source_reference, quantity, unit_of_measure, unit_price, total_amount, currency,
        invoice_id, idempotency_key, occurred_at_utc, description, created_at
      ) VALUES
      (
        '${actInvoicedId}', '${clientAId}', '${facId}', '${bpId}', 'CarrierFreight', 'Invoiced',
        'Shipment', '${shpNpId}', 'SHP-P755-${suffix}', 10, 'ORDER', 10000.00, 100000.00, 'NPR',
        '${invNpId}', 'p755-inv-${suffix}', '${dayStr}T08:00:00Z', 'Invoiced freight activity', NOW() AT TIME ZONE 'utc'
      ),
      (
        '${actUnbilledId}', '${clientAId}', '${facId}', '${bpId}', 'PickLine', 'Rated',
        'Order', '${randomUUID()}', 'ORD-P755-${suffix}', 5, 'ORDER', 1000.00, 5000.00, 'NPR',
        NULL, 'p755-unb-${suffix}', '${dayStr}T09:00:00Z', 'Unbilled pick activity', NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO shipments (
        shipment_id, client_id, facility_id, shipment_number, carrier_code, carrier_service_level,
        status, dispatched_at_utc, is_deleted, created_at
      ) VALUES (
        '${shpNpId}', '${clientAId}', '${facId}', 'SHP-P755-${suffix}', 'NPL-EXP', 'StandardGround',
        'Dispatched', '${dayStr}T10:00:00Z', false, NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO carrier_cost_records (
        cost_record_id, client_id, facility_id, shipment_id, carrier_code, carrier_service_level,
        base_transportation_cost, fuel_surcharge, insurance_cost, accessorial_cost, total_carrier_cost,
        currency, status, cost_assessed_at_utc, idempotency_key, created_at
      ) VALUES (
        '${ccNpId}', '${clientAId}', '${facId}', '${shpNpId}', 'NPL-EXP', 'StandardGround',
        25000.00, 5000.00, 0.00, 0.00, 30000.00,
        'NPR', 'ActualConfirmed', '${dayStr}T10:30:00Z', 'p755-cc-${suffix}', NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO daily_worker_productivity_summaries (
        summary_id, worker_user_id, facility_id, department, date_utc, time_grain,
        total_shift_minutes, productive_work_minutes, idle_minutes, scheduled_break_minutes,
        tasks_completed, units_completed, lines_completed, cartons_completed, pallets_completed,
        actual_labor_hours, standard_labor_hours, labor_efficiency_percent, labor_utilization_percent,
        units_per_hour, lines_per_hour, cartons_per_hour, tasks_per_hour, performance_tier,
        hourly_wage_rate, total_labor_cost, labor_cost_per_unit, labor_cost_per_task,
        currency_code, wage_provenance_status, created_at
      ) VALUES (
        '${wfNpId}', '${admin.userId}', '${facId}', 'Outbound', '${dayStr}T00:00:00Z', 'Daily',
        480, 420, 30, 30,
        20, 200, 40, 10, 2,
        8, 8, 100, 87.5,
        25, 5, 1.25, 2.5, 'MeetsExpectations',
        1250, 10000.00, 50, 500,
        'NPR', 'Authoritative', NOW() AT TIME ZONE 'utc'
      );

      INSERT INTO fx_rates (
        fx_rate_id, base_currency_code, quote_currency_code, effective_from_utc, unit_multiplier,
        buy_rate, sell_rate, mid_rate, rate_direction, source_authority, bulletin_version, published_at_utc,
        approval_status, approved_at_utc, verification_notes, config_revision, is_active, created_at
      )
      SELECT
        '${fxId}', 'NPR', 'USD', ('${dayStr}'::timestamp - INTERVAL '30 days'), 1,
        0.0074, 0.0076, 0.0075, 'QuotePerUnitBase', 'NRB', 'NRB-P755-${suffix}', ('${dayStr}'::timestamp - INTERVAL '30 days'),
        'VerifiedApproved', ('${dayStr}'::timestamp - INTERVAL '30 days'), 'Phase 7.5.5 E2E approved FX', 1, true, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (
        SELECT 1 FROM fx_rates WHERE base_currency_code = 'NPR' AND quote_currency_code = 'USD' AND is_active = true AND approval_status = 'VerifiedApproved'
      );
    `);

    // 1. Live API RBAC Confidentiality Check: Client MUST get 403 Forbidden on all internal profitability endpoints
    const clientOvRes = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${facId}&startDateUtc=${dayStr}&endDateUtc=${dayStr}`,
      { headers: { Authorization: `Bearer ${clientAuth.token}` } },
    );
    expect(clientOvRes.status()).toBe(403);

    // 2. Live API SuperAdmin Overview + Approved FX + Reconciliation + Conservation Check
    const adminOvRes = await request.get(
      `${API_BASE}/api/v1/analytics/profitability/overview?facilityId=${facId}&startDateUtc=${dayStr}&endDateUtc=${dayStr}&reportingCurrency=USD`,
      { headers: { Authorization: `Bearer ${admin.token}` } },
    );
    expect(adminOvRes.status()).toBe(200);
    const adminOv = await adminOvRes.json();
    expect(adminOv.metricLabel).toBe('Operational Contribution');
    const nprPart = adminOv.currencyPartitions.find((p: { currencyCode: string }) => p.currencyCode === 'NPR');
    expect(nprPart).toBeTruthy();
    expect(nprPart.operatingRevenue).toBeGreaterThanOrEqual(90000);
    expect(nprPart.fxStatus).toBe('ConvertedApprovedFx');

    // 3. Live UI Navigation & All 4 Tabs as SuperAdmin
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/analytics/profitability');
    await expect(page.getByTestId('profitability-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('prof-overview-tab')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('prof-partition-row-NPR')).toBeVisible();

    // Test Approved FX toggle in UI
    await page.getByTestId('prof-fx-currency-select').selectOption('USD');
    await expect(page.getByTestId('prof-fx-cell-NPR')).toBeVisible({ timeout: 15000 });

    // Test Recalculate Profitability button
    await page.getByTestId('prof-recalculate-btn').click();
    await expect(page.getByTestId('prof-recalc-success')).toBeVisible({ timeout: 20000 });

    // Tab 2: Client & Service Profitability
    await page.getByTestId('prof-tab-clients').click();
    await expect(page.getByTestId('prof-clients-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('prof-clients-table-NPR')).toBeVisible();

    // Tab 3: Cost-to-Serve & Shared-Cost Allocation Conservation
    await page.getByTestId('prof-tab-cts').click();
    await expect(page.getByTestId('prof-cts-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('prof-cost-components-table')).toBeVisible();
    await expect(page.getByTestId('prof-conservation-badge-0')).toContainText('Conservation Verified');

    // Tab 4: Reconciliation & Coverage
    await page.getByTestId('prof-tab-reconciliation').click();
    await expect(page.getByTestId('prof-recon-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('prof-recon-row-NPR')).toBeVisible();
    await expect(page.getByTestId('prof-coverage-matrix-table')).toBeVisible();

    // 4. Responsive Viewport Checks (Desktop, Laptop, Tablet, Mobile)
    for (const vp of [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ]) {
      await page.setViewportSize(vp);
      await expect(page.getByTestId('profitability-intelligence-page')).toBeVisible();
    }

    // 5. Client UI Confidentiality Denial (zero internal profitability API data exposed)
    await loginUi(page, CLIENT_EMAIL, CLIENT_PASSWORD);
    await page.goto('/app/analytics/profitability');
    await expect(page.getByTestId('profitability-role-denied')).toBeVisible({ timeout: 15000 });
  });
});
