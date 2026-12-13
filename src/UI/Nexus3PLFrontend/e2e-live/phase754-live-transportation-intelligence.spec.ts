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

async function switchHeaderFacility(page: Page, facilityCode: string) {
  const select = page.locator('header select').first();
  await expect(select).toBeVisible({ timeout: 15000 });
  const options = await select.locator('option').allTextContents();
  const matchIdx = options.findIndex((o) => o.includes(facilityCode));
  expect(matchIdx, `Facility ${facilityCode} not found in header switcher: ${options.join(', ')}`).toBeGreaterThanOrEqual(0);
  const value = await select.locator('option').nth(matchIdx).getAttribute('value');
  expect(value).toBeTruthy();
  await select.selectOption(value!);
}

test.describe('Phase 7.5.4 Live Backend Transportation & Carrier Intelligence E2E (All 21 Mandatory Scenarios)', () => {
  test('Multi-country NP/NPR & US/USD workflows, OTDR/FADR/percentiles, freight reconciliation, missing SLA/FX, live permission revocation, Client/Driver RBAC, obsolete-response fencing, error/retry, and 4-viewport responsiveness', async ({ page, request }) => {
    test.setTimeout(120000);

    const suffix = randomUUID().replace(/-/g, '').slice(0, 6).toUpperCase();
    const todayIso = new Date().toISOString().slice(0, 10);
    const { token: adminToken } = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const adminHeaders = { Authorization: `Bearer ${adminToken}` };

    // 1. Provision Nepal (NP / NPR / Asia/Kathmandu) and Missing-SLA facility
    const npFacResp = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: adminHeaders,
      data: {
        facilityCode: `KTM754${suffix}`,
        name: `Kathmandu Transport Hub ${suffix}`,
        countryCode: 'NP',
        timezone: 'Asia/Kathmandu',
        defaultCurrencyCode: 'NPR',
        addressLine1: 'Ring Road, Lalitpur',
        city: 'Kathmandu',
        stateOrProvince: 'Bagmati',
        postalCode: '44600',
      },
    });
    expect(npFacResp.ok(), `Failed creating NP facility: ${await npFacResp.text()}`).toBe(true);
    const npFac = await npFacResp.json();
    const npFacId: string = npFac.id;

    const noSlaResp = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: adminHeaders,
      data: {
        facilityCode: `NSL754${suffix}`,
        name: `No-SLA Site ${suffix}`,
        countryCode: 'US',
        timezone: 'America/New_York',
        defaultCurrencyCode: 'USD',
        addressLine1: '200 Test Blvd',
        city: 'Newark',
        stateOrProvince: 'NJ',
        postalCode: '07102',
      },
    });
    expect(noSlaResp.ok(), `Failed creating No-SLA facility: ${await noSlaResp.text()}`).toBe(true);
    const noSlaFac = await noSlaResp.json();
    const noSlaFacId: string = noSlaFac.id;

    // Fetch existing US facility (FAC-ORD1) and seeded Client
    const facListResp = await request.get(`${API_BASE}/api/v1/facilities`, { headers: adminHeaders });
    const facList: Array<{ id: string; facilityCode: string }> = await facListResp.json();
    const usFac = facList.find((f) => f.facilityCode === 'FAC-ORD1') ?? facList[0];
    const usFacId = usFac.id;

    const clientId = execSql(`SELECT client_id FROM clients WHERE is_deleted = false LIMIT 1;`);
    expect(clientId).toBeTruthy();

    // Provision Staff (Performance + Financial) and Driver users
    const createUser = async (email: string, first: string, last: string, userType: string, assignedFacilityId: string | null) => {
      const r = await request.post(`${API_BASE}/api/v1/users`, {
        headers: adminHeaders,
        data: { email, password: 'User123!@#', firstName: first, lastName: last, userType, assignedFacilityId },
      });
      expect(r.ok(), `Failed creating user ${email}: ${await r.text()}`).toBe(true);
      return await r.json();
    };

    const staffEmail = `tr.staff.${suffix.toLowerCase()}@3pl.test`;
    const driverEmail = `tr.drv.${suffix.toLowerCase()}@3pl.test`;
    const staffUser = await createUser(staffEmail, 'Nabin', 'Karki', 'Staff', npFacId);
    const driverUser = await createUser(driverEmail, 'Hari', 'Driver', 'Driver', null);

    const staffRoleId = Math.floor(60000 + Math.random() * 9000);
    const rpBase = staffRoleId * 10;
    const shipNp1 = randomUUID();
    const shipNp2 = randomUUID();
    const shipNp3 = randomUUID();
    const shipUs1 = randomUUID();
    const shipNoSla = randomUUID();

    // Seed Currencies, Roles/Permissions, CarrierSlaComplianceRecords, and Multi-Currency CarrierCostRecords (NPR + EUR missing FX + USD)
    execSql(`
      INSERT INTO currencies (currency_code, numeric_code, name, symbol, minor_units, symbol_before_amount, is_active, created_at)
      VALUES
        ('NPR', '524', 'Nepalese Rupee', 'Rs', 2, true, true, NOW() AT TIME ZONE 'utc'),
        ('USD', '840', 'US Dollar', '$', 2, true, true, NOW() AT TIME ZONE 'utc'),
        ('EUR', '978', 'Euro', '€', 2, true, true, NOW() AT TIME ZONE 'utc')
      ON CONFLICT (currency_code) DO NOTHING;

      INSERT INTO roles (role_id, role_name, description, is_system_role, created_at) VALUES
        (${staffRoleId}, 'TR_StaffFin_${suffix}', 'Transport + Fin', false, NOW() AT TIME ZONE 'utc');

      INSERT INTO role_permissions (role_perm_id, role_id, permission_key, access_level, created_at) VALUES
        (${rpBase + 1}, ${staffRoleId}, 'analytics:transportation:view', 'Read', NOW() AT TIME ZONE 'utc'),
        (${rpBase + 2}, ${staffRoleId}, 'analytics:transportation:financial:view', 'Read', NOW() AT TIME ZONE 'utc'),
        (${rpBase + 3}, ${staffRoleId}, 'facilities:view', 'Read', NOW() AT TIME ZONE 'utc');

      INSERT INTO user_roles (user_id, role_id, assigned_at) VALUES
        ('${staffUser.id}', ${staffRoleId}, NOW() AT TIME ZONE 'utc');

      -- NP: 3 dispatched -> 2 delivered (1 on-time, 1 late with exception), 1 in-transit -> OTDR = 50.0%, FADR = 50.0%
      -- US: 1 dispatched -> 1 delivered on-time -> OTDR = 100.0%
      -- NoSLA: 1 dispatched -> 1 delivered with NULL EDD -> OTDR = Not available (missing SLA notice!)
      INSERT INTO carrier_sla_compliance_records (
        compliance_record_id, shipment_id, tracking_number, carrier_code, carrier_service_level,
        facility_id, client_id, origin_region, destination_country, country_normalization_status,
        destination_state_or_region, destination_postal_prefix,
        dispatched_at_utc, estimated_delivery_date_utc, delivered_at_utc,
        attempt_count, is_first_attempt_success, first_attempt_at_utc,
        contractual_transit_days, actual_transit_days, transit_time_variance_days,
        is_on_time, has_delivery_exception, qualifying_exceptions_count,
        sla_policy_version, evaluation_status, created_at
      ) VALUES
        ('${randomUUID()}', '${shipNp1}', 'TRK-NP1-${suffix}', 'NPLEXP', 'StandardGround',
         '${npFacId}', '${clientId}', 'NP', 'NP', 'Normalized', 'BAGMATI', '446',
         ('${todayIso}'::timestamp - INTERVAL '3 days'), ('${todayIso}'::timestamp - INTERVAL '1 day'), ('${todayIso}'::timestamp - INTERVAL '2 days'),
         1, true, ('${todayIso}'::timestamp - INTERVAL '2 days'), 2, 1.0, -1.0, true, false, 0, 'v1', 'Evaluated', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${shipNp2}', 'TRK-NP2-${suffix}', 'NPLEXP', 'StandardGround',
         '${npFacId}', '${clientId}', 'NP', 'NP', 'Normalized', 'BAGMATI', '446',
         ('${todayIso}'::timestamp - INTERVAL '4 days'), ('${todayIso}'::timestamp - INTERVAL '2 days'), ('${todayIso}'::timestamp - INTERVAL '1 day'),
         2, false, ('${todayIso}'::timestamp - INTERVAL '2 days'), 2, 3.0, 1.0, false, true, 1, 'v1', 'Evaluated', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${shipNp3}', 'TRK-NP3-${suffix}', 'NPLEXP', 'SecondDayAir',
         '${npFacId}', '${clientId}', 'NP', 'NP', 'Normalized', 'BAGMATI', '446',
         ('${todayIso}'::timestamp - INTERVAL '1 day'), ('${todayIso}'::timestamp + INTERVAL '1 day'), NULL,
         0, false, NULL, 2, NULL, NULL, NULL, false, 0, 'v1', 'Evaluated', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${shipUs1}', 'TRK-US1-${suffix}', 'UPS754', 'StandardGround',
         '${usFacId}', '${clientId}', 'US', 'US', 'Normalized', 'IL', '606',
         ('${todayIso}'::timestamp - INTERVAL '3 days'), ('${todayIso}'::timestamp - INTERVAL '1 day'), ('${todayIso}'::timestamp - INTERVAL '1 day'),
         1, true, ('${todayIso}'::timestamp - INTERVAL '1 day'), 2, 2.0, 0.0, true, false, 0, 'v1', 'Evaluated', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${shipNoSla}', 'TRK-NSL-${suffix}', 'NOSLA', 'StandardGround',
         '${noSlaFacId}', '${clientId}', 'US', 'US', 'Normalized', 'NJ', '071',
         ('${todayIso}'::timestamp - INTERVAL '2 days'), NULL, ('${todayIso}'::timestamp - INTERVAL '1 day'),
         1, true, ('${todayIso}'::timestamp - INTERVAL '1 day'), 0, 1.0, NULL, NULL, false, 0, 'Default', 'IndeterminateDueToMissingPolicy', NOW() AT TIME ZONE 'utc');

      -- US: 30 delivered valid observations (1.0..30.0 days -> n = 30 >= 30 statistically reliable! P50 = 15.5, P75 = 22.75, P90 = 27.1, P95 = 28.55!)
      -- Plus 1 cross-currency shipment on NP (USD expected 100 + NPR actual 13500) + 1 explicit zero NPR charge!
      INSERT INTO carrier_sla_compliance_records (
        compliance_record_id, shipment_id, tracking_number, carrier_code, carrier_service_level,
        facility_id, client_id, origin_region, destination_country, country_normalization_status,
        destination_state_or_region, destination_postal_prefix,
        dispatched_at_utc, estimated_delivery_date_utc, delivered_at_utc,
        attempt_count, is_first_attempt_success, first_attempt_at_utc,
        contractual_transit_days, actual_transit_days, transit_time_variance_days,
        is_on_time, has_delivery_exception, qualifying_exceptions_count,
        sla_policy_version, evaluation_status, created_at
      )
      SELECT
        gen_random_uuid(), gen_random_uuid(), 'TRK-US30-' || g || '-${suffix}', 'UPS754', 'StandardGround',
        '${usFacId}', '${clientId}', 'US', 'US', 'Normalized', 'IL', '606',
        ('${todayIso}'::timestamp - INTERVAL '5 days'), ('${todayIso}'::timestamp + INTERVAL '35 days'), ('${todayIso}'::timestamp - INTERVAL '1 day'),
        1, true, ('${todayIso}'::timestamp - INTERVAL '1 day'), 2, g::numeric, (g - 2)::numeric,
        true, false, 0, 'v1', 'Evaluated', NOW() AT TIME ZONE 'utc'
      FROM generate_series(1, 30) AS g;

      -- Seed sentinel DailyCarrierPerformanceRecord on US facility (Facility B) to verify NP recalculation never touches US!
      INSERT INTO daily_carrier_performance_records (
        record_id, carrier_code, carrier_service_level, facility_id, client_id, date_utc, time_grain,
        dispatched_shipments_count, delivered_shipments_count, in_transit_shipments_count, overdue_in_transit_count,
        completed_delivery_outcomes_count, on_time_delivered_count, late_delivered_count, first_attempt_delivered_count,
        delivery_exceptions_count, total_transit_days_sum, created_at
      ) VALUES (
        '${randomUUID()}', 'SENTINEL-B', 'StandardGround', '${usFacId}', '${clientId}', ('${todayIso}'::timestamp - INTERVAL '2 days'), 'Daily',
        77, 0, 77, 0, 0, 0, 0, 0, 0, 0, NOW() AT TIME ZONE 'utc'
      );

      -- Seed VerifiedApproved USD -> NPR FX rate (1 USD = 135 NPR) if not already seeded
      INSERT INTO fx_rates (
        fx_rate_id, base_currency_code, quote_currency_code, effective_from_utc, unit_multiplier,
        buy_rate, sell_rate, mid_rate, rate_direction, source_authority, bulletin_version, published_at_utc,
        approval_status, approved_at_utc, verification_notes, config_revision, is_active, created_at
      )
      SELECT
        '${randomUUID()}', 'USD', 'NPR', ('${todayIso}'::timestamp - INTERVAL '30 days'), 1,
        134.5, 135.5, 135.0, 'QuotePerUnitBase', 'NRB', 'NRB-E2E-${suffix}', ('${todayIso}'::timestamp - INTERVAL '30 days'),
        'VerifiedApproved', ('${todayIso}'::timestamp - INTERVAL '30 days'), 'E2E approved FX', 1, true, NOW() AT TIME ZONE 'utc'
      WHERE NOT EXISTS (
        SELECT 1 FROM fx_rates
        WHERE base_currency_code = 'USD' AND quote_currency_code = 'NPR' AND is_active = true AND approval_status = 'VerifiedApproved'
      );

      -- Seed Shipments rows for FK on carrier_cost_records
      INSERT INTO shipments (
        shipment_id, shipment_number, client_id, facility_id, carrier_code, carrier_service_level,
        status, dispatched_at_utc, is_deleted, created_at
      ) VALUES
        ('${shipNp1}', 'SHP-NP1-${suffix}', '${clientId}', '${npFacId}', 'NPLEXP', 'StandardGround', 'Dispatched', ('${todayIso}'::timestamp - INTERVAL '3 days'), false, NOW() AT TIME ZONE 'utc'),
        ('${shipNp2}', 'SHP-NP2-${suffix}', '${clientId}', '${npFacId}', 'NPLEXP', 'StandardGround', 'Dispatched', ('${todayIso}'::timestamp - INTERVAL '4 days'), false, NOW() AT TIME ZONE 'utc'),
        ('${shipNp3}', 'SHP-NP3-${suffix}', '${clientId}', '${npFacId}', 'NPLEXP', 'SecondDayAir', 'Dispatched', ('${todayIso}'::timestamp - INTERVAL '1 day'), false, NOW() AT TIME ZONE 'utc'),
        ('${shipUs1}', 'SHP-US1-${suffix}', '${clientId}', '${usFacId}', 'UPS754', 'StandardGround', 'Dispatched', ('${todayIso}'::timestamp - INTERVAL '3 days'), false, NOW() AT TIME ZONE 'utc');

      -- Seed Freight Cost Records:
      -- NP: shipNp1 NPR (expected 1000, reconciled 1150 -> +150 variance), shipNp2 EUR 40 (FxUnavailable!),
      --     shipNp3 cross-currency SAME shipment (USD expected 100 + NPR actual 13500 -> independent partitions + approved FX on USD!)
      -- US: shipUs1 USD 25 reconciled
      INSERT INTO carrier_cost_records (
        cost_record_id, client_id, facility_id, shipment_id, carrier_code, carrier_service_level,
        tracking_number, base_transportation_cost, fuel_surcharge, insurance_cost, accessorial_cost, total_carrier_cost,
        currency, status, cost_assessed_at_utc, idempotency_key, created_at
      ) VALUES
        ('${randomUUID()}', '${clientId}', '${npFacId}', '${shipNp1}', 'NPLEXP', 'StandardGround', 'TRK-NP1-${suffix}', 1000, 0, 0, 0, 1000, 'NPR', 'Estimated', ('${todayIso}'::timestamp - INTERVAL '2 days'), 'e2e-np1-est-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${clientId}', '${npFacId}', '${shipNp1}', 'NPLEXP', 'StandardGround', 'TRK-NP1-${suffix}', 1100, 50, 0, 0, 1150, 'NPR', 'Reconciled', ('${todayIso}'::timestamp - INTERVAL '1 day'), 'e2e-np1-rec-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${clientId}', '${npFacId}', '${shipNp2}', 'NPLEXP', 'StandardGround', 'TRK-NP2-${suffix}', 40, 0, 0, 0, 40, 'EUR', 'Invoiced', ('${todayIso}'::timestamp - INTERVAL '1 day'), 'e2e-np2-eur-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${clientId}', '${npFacId}', '${shipNp3}', 'NPLEXP', 'SecondDayAir', 'TRK-NP3-${suffix}', 100, 0, 0, 0, 100, 'USD', 'Estimated', ('${todayIso}'::timestamp - INTERVAL '1 day'), 'e2e-np3-usd-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${clientId}', '${npFacId}', '${shipNp3}', 'NPLEXP', 'SecondDayAir', 'TRK-NP3-${suffix}', 13500, 0, 0, 0, 13500, 'NPR', 'Invoiced', ('${todayIso}'::timestamp - INTERVAL '1 day'), 'e2e-np3-npr-${suffix}', NOW() AT TIME ZONE 'utc'),
        ('${randomUUID()}', '${clientId}', '${usFacId}', '${shipUs1}', 'UPS754', 'StandardGround', 'TRK-US1-${suffix}', 25, 0, 0, 0, 25, 'USD', 'Reconciled', ('${todayIso}'::timestamp - INTERVAL '1 day'), 'e2e-us1-rec-${suffix}', NOW() AT TIME ZONE 'utc');
    `);

    // -------------------------------------------------------------------------
    // SCENARIOS 1–13, 15, 16, 20, 21: SuperAdmin multi-country live browser flow
    // -------------------------------------------------------------------------
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.locator('a[href="/app/analytics/transportation"]').first().click();
    await expect(page.getByTestId('transportation-intelligence-page')).toBeVisible({ timeout: 20000 });

    // Switch to Nepal (NP / NPR)
    await switchHeaderFacility(page, `KTM754${suffix}`);
    await expect(page.getByTestId('transport-overview-kpis')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('kpi-transport-otdr')).toContainText('50.0%');
    await expect(page.getByTestId('kpi-transport-fadr')).toContainText('50.0%');
    await expect(page.getByTestId('kpi-transport-volumes')).toContainText('3 / 2');
    await expect(page.getByTestId('overview-carrier-row-NPLEXP')).toBeVisible();

    // Carrier Scorecard Comparison & Drill-Down
    await page.getByTestId('overview-carrier-row-NPLEXP').click();
    await expect(page.getByTestId('carrier-comparison-panel')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('carrier-detail-scorecard')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('scorecard-insufficient-sample')).toContainText('minimum 30 required');

    // Transit Percentiles (PercentileRangeChartSvg), Insufficient Sample (<30), and Delivery Exceptions
    await page.getByTestId('transport-tab-transit').click();
    await expect(page.getByTestId('transit-percentile-chart')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('transit-percentile-chart-insufficient-sample')).toBeVisible();
    await expect(page.getByTestId('transit-histogram-chart')).toBeVisible();
    await expect(page.getByTestId('delivery-exceptions-panel')).toBeVisible();

    // Freight Costs & Reconciliation (NPR + USD + EUR native partitions, same-shipment USD expected + NPR actual, FxUnavailable, Variance +150)
    await page.getByTestId('transport-tab-freight').click();
    await expect(page.getByTestId('freight-currency-partitions-panel')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('freight-partition-NPR')).toContainText('NPR 14650.00'); // 1150 + 13500
    await expect(page.getByTestId('freight-partition-USD')).toContainText('USD 100.00');
    await expect(page.getByTestId('freight-partition-USD')).toContainText('Not available'); // no USD actual
    await expect(page.getByTestId('freight-partition-EUR')).toContainText('FxUnavailable');
    await expect(page.getByTestId('freight-reconciliation-panel')).toContainText(`TRK-NP1-${suffix}`);
    await expect(page.getByTestId('freight-reconciliation-panel')).toContainText(`TRK-NP3-${suffix}`);
    await expect(page.getByTestId(`recon-row-TRK-NP1-${suffix}`)).toContainText('AuthoritativeQuote');
    await expect(page.getByTestId(`recon-row-TRK-NP2-${suffix}`)).toContainText('Unavailable');

    // P754-F07: Trigger authorized scoped recalculation via live UI button, verify persisted cross-date DB rebuild & Facility B isolation!
    await page.getByTestId('transport-tab-overview').click();
    await expect(page.getByTestId('transport-recalculate-btn')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('transport-recalculate-btn').click();
    await expect(page.getByTestId('transport-recalc-banner')).toContainText('Completed', { timeout: 15000 });
    const sentinelAfterRecalc = execSql(`SELECT dispatched_shipments_count FROM daily_carrier_performance_records WHERE facility_id = '${usFacId}' AND carrier_code = 'SENTINEL-B' LIMIT 1;`);
    expect(sentinelAfterRecalc).toBe('77'); // Facility B completely untouched!
    const npDeliveredRebuilt = execSql(`SELECT COALESCE(SUM(delivered_shipments_count), 0) FROM daily_carrier_performance_records WHERE facility_id = '${npFacId}' AND carrier_code = 'NPLEXP';`);
    expect(Number(npDeliveredRebuilt)).toBeGreaterThanOrEqual(2);
    const npLaneRebuilt = execSql(`SELECT COALESCE(SUM(delivered_shipments_count), 0) FROM lane_transit_summaries WHERE origin_facility_id = '${npFacId}' AND carrier_code = 'NPLEXP';`);
    expect(Number(npLaneRebuilt)).toBeGreaterThanOrEqual(2);

    // Switch to US/USD facility & verify >= 30 statistically reliable transit distribution WITH EXACT P50/P75/P90/P95 percentiles + USD partition!
    await switchHeaderFacility(page, usFac.facilityCode);
    await expect(page.getByTestId('transport-sample-pill')).toContainText('Reliable', { timeout: 15000 });
    await page.getByTestId('transport-tab-transit').click();
    await expect(page.getByTestId('transit-percentile-chart')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('transit-percentile-chart-insufficient-sample')).toHaveCount(0);

    // Assert exact P50/P75/P90/P95 percentile values on UPS754 (n = 31: [1, 2, 2, 3..30] -> P50=15.00, P75=22.50, P90=27.00, P95=28.50)
    const thirtyDaysAgoIso = new Date(Date.now() - 30 * 86400 * 1000).toISOString().slice(0, 10);
    const usDistResp = await request.get(
      `${API_BASE}/api/v1/analytics/transportation/carriers/UPS754/transit-time-distribution?facilityId=${usFacId}&startDateUtc=${thirtyDaysAgoIso}T00:00:00Z&endDateUtc=${todayIso}T00:00:00Z`,
      { headers: adminHeaders },
    );
    expect(usDistResp.ok(), `Transit distribution failed: HTTP ${usDistResp.status()} ${await usDistResp.text()}`).toBe(true);
    const usDist = await usDistResp.json();
    expect(usDist.sampleSize).toBe(31);
    expect(usDist.isStatisticallyReliable).toBe(true);
    expect(usDist.medianDays).toBe(15);
    expect(usDist.p75Days).toBe(22.5);
    expect(usDist.p90Days).toBe(27);
    expect(usDist.p95Days).toBe(28.5);

    await page.getByTestId('transit-percentile-chart').getByRole('button', { name: /Toggle percentile chart and table view/i }).click();
    await expect(page.getByTestId('transit-percentile-chart')).toContainText('15.00');
    await expect(page.getByTestId('transit-percentile-chart')).toContainText('22.50');
    await expect(page.getByTestId('transit-percentile-chart')).toContainText('27.00');
    await expect(page.getByTestId('transit-percentile-chart')).toContainText('28.50');

    await page.getByTestId('transport-tab-freight').click();
    await expect(page.getByTestId('freight-partition-USD')).toContainText('USD 25.00', { timeout: 15000 });

    // Switch to Missing-SLA facility & verify missing SLA notice
    await switchHeaderFacility(page, `NSL754${suffix}`);
    await page.getByTestId('transport-tab-overview').click();
    await expect(page.getByTestId('transport-missing-sla-notice')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('kpi-transport-otdr')).toContainText('Not available');

    // Synchronized delayed obsolete-response protection on facility switch
    await switchHeaderFacility(page, `KTM754${suffix}`);
    await expect(page.getByTestId('kpi-transport-otdr')).toContainText('50.0%', { timeout: 15000 });
    let releaseDelayed!: () => void;
    const delayedGate = new Promise<void>((resolve) => { releaseDelayed = resolve; });
    await page.route(`**/api/v1/analytics/transportation/overview?*facilityId=${npFacId}*`, async (route) => {
      await delayedGate;
      try { await route.continue(); } catch { /* legitimately aborted */ }
    });
    await page.getByTestId('transport-refresh-btn').click();
    await switchHeaderFacility(page, usFac.facilityCode);
    await expect(page.getByTestId('kpi-transport-otdr')).toContainText('100.0%', { timeout: 15000 });
    releaseDelayed();
    await page.unroute(`**/api/v1/analytics/transportation/overview?*facilityId=${npFacId}*`);
    await expect(page.getByTestId('kpi-transport-otdr')).toContainText('100.0%');

    // Transient 500 error -> Retry recovery
    let failOnce = true;
    await page.route(`**/api/v1/analytics/transportation/overview?*`, async (route) => {
      if (failOnce) {
        failOnce = false;
        await route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: 'Transient 500' }) });
        return;
      }
      try { await route.continue(); } catch { /* ignore */ }
    });
    await page.getByTestId('transport-refresh-btn').click();
    await expect(page.getByTestId('transport-overview-error')).toBeVisible({ timeout: 15000 });
    await page.unroute(`**/api/v1/analytics/transportation/overview?*`);
    await page.getByTestId('transport-overview-error').getByRole('button', { name: /Retry/i }).click();
    await expect(page.getByTestId('transport-overview-kpis')).toBeVisible({ timeout: 15000 });

    // 4-viewport responsive verification across all 4 tabs
    await switchHeaderFacility(page, `KTM754${suffix}`);
    await expect(page.getByTestId('transport-overview-kpis')).toBeVisible({ timeout: 15000 });
    for (const vp of [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ]) {
      await page.setViewportSize(vp);
      for (const tabKey of ['overview', 'carriers', 'transit', 'freight']) {
        await page.getByTestId(`transport-tab-${tabKey}`).click();
        await expect(page.getByTestId('transportation-intelligence-page')).toBeVisible();
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expect(overflow, `Overflow > 4px at ${vp.width}x${vp.height} tab=${tabKey}`).toBeLessThanOrEqual(4);
      }
    }
    await page.setViewportSize({ width: 1440, height: 900 });

    // -------------------------------------------------------------------------
    // SCENARIOS 14, 17, 18, 19: Live DB revocation, Client restriction, unauthorized mutation 403, Driver 403
    // -------------------------------------------------------------------------
    const { token: staffToken } = await apiLogin(request, staffEmail, 'User123!@#');
    const finBefore = await request.get(
      `${API_BASE}/api/v1/analytics/transportation/freight/summary?facilityId=${npFacId}&startDateUtc=${todayIso}T00:00:00Z&endDateUtc=${todayIso}T00:00:00Z`,
      { headers: { Authorization: `Bearer ${staffToken}`, 'X-Facility-Id': npFacId } },
    );
    expect(finBefore.status()).toBe(200);

    // P754-F06: Read-only TransportationView Staff gets 403 Forbidden on POST /recalculate!
    const staffReadOnlyRecalc = await request.post(`${API_BASE}/api/v1/analytics/transportation/recalculate`, {
      headers: { Authorization: `Bearer ${staffToken}`, 'X-Facility-Id': npFacId },
      data: { facilityId: npFacId, startDateUtc: `${todayIso}T00:00:00Z`, endDateUtc: `${todayIso}T00:00:00Z` },
    });
    expect(staffReadOnlyRecalc.status()).toBe(403);

    // Revoke TransportationFinancialView in live PostgreSQL -> immediate 403 with SAME JWT!
    execSql(`DELETE FROM role_permissions WHERE role_perm_id = ${rpBase + 2};`);
    const finAfter = await request.get(
      `${API_BASE}/api/v1/analytics/transportation/freight/summary?facilityId=${npFacId}&startDateUtc=${todayIso}T00:00:00Z&endDateUtc=${todayIso}T00:00:00Z`,
      { headers: { Authorization: `Bearer ${staffToken}`, 'X-Facility-Id': npFacId } },
    );
    expect(finAfter.status()).toBe(403);

    // Client denied 403 on buy-side freight/summary & POST recalculate
    const { token: clientToken } = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);
    const cliFinDeny = await request.get(
      `${API_BASE}/api/v1/analytics/transportation/freight/summary?facilityId=${npFacId}&startDateUtc=${todayIso}T00:00:00Z&endDateUtc=${todayIso}T00:00:00Z`,
      { headers: { Authorization: `Bearer ${clientToken}` } },
    );
    expect(cliFinDeny.status()).toBe(403);

    const cliRecalcDeny = await request.post(`${API_BASE}/api/v1/analytics/transportation/recalculate`, {
      headers: { Authorization: `Bearer ${clientToken}` },
      data: { facilityId: npFacId, startDateUtc: `${todayIso}T00:00:00Z`, endDateUtc: `${todayIso}T00:00:00Z` },
    });
    expect(cliRecalcDeny.status()).toBe(403);

    // Driver denied 403 on HTTP API
    const { token: drvToken } = await apiLogin(request, driverEmail, 'User123!@#');
    const drvDeny = await request.get(
      `${API_BASE}/api/v1/analytics/transportation/overview?facilityId=${npFacId}&startDateUtc=${todayIso}T00:00:00Z&endDateUtc=${todayIso}T00:00:00Z`,
      { headers: { Authorization: `Bearer ${drvToken}` } },
    );
    expect(drvDeny.status()).toBe(403);
  });
});
